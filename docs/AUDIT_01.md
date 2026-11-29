# Neutraled Status Audit Report (AUDIT-01)

> Executed by: DSH | Time: 2026-11-19 22:30–22:50 (Asia/Shanghai) | Baseline: `main` @ `5f2fe7c` (in sync with `origin/main`)
> Scope: status audit and proposals only; no business code changed, no refactoring, no changes to saves or mods. This report is the phase-one deliverable.
> Relation to `docs/HANDOFF_AI.md`: this report **verifies item by item** the TODOs and technical debt in the handoff document, and corrects 3 statements in it that do not match the current code (see §3.2).

## 1. Current Repository and Working-Tree State [measured]

| Item | Result |
| --- | --- |
| Branch / HEAD | `main` @ `5f2fe7c` (docs(handoff): sync the push result and release package status…) |
| Remote | `origin/main` = `5f2fe7c`; `git status -sb` shows `## main...origin/main` (no ahead/behind) |
| Total commits | 101 |
| Uncommitted | Only `?? index/entities.json` (4,976,971 B, an old generated artifact, neither committed nor in `.gitignore`) |
| tag | `v1.0.0 v1.0.1 v1.0.3 v1.0.4 v1.0.5 v1.0.6 v1.0.7` (**no tag for 1.1.x / 1.2.x**) |
| Product version | `1.2.1` (the four csproj files gui / mapedit / builder / studio); `AssemblyVersion` is `1.2.0.0`, builder is the exception at `1.0.1.0` (bound at plugin compile time, explained in a comment) |
| Working-tree health | No conflicts, no stash, no missing important ignored files; `bin/` is `.gitignore`d (the user entry point is overwritten by hand, see §4/H1) |

## 2. Module Responsibilities and Dependencies [measured]

```
bin\ntl-gui.exe  (self-contained single file 64.2 MB; Program.Main decides GUI or CLI)
   ├─ gui/        entry dispatch + the four pages deploy/mod/saves/tools   8 .cs files (MainForm.cs 107,860 B)
   ├─ builder/    CLI body + Injector + cache + backup + fonts   121 .cs files / 37,096 lines
   ├─ mapedit/    MER editor (Library, references the four UTMT dlls)     88 .cs files / 42,131 lines
   ├─ studio/     early standalone editor (capabilities merged into MER)  8 .cs files
   └─ api/        runtime GML injection layer (409 .gml files)
```

- **Project references**: `gui` → `builder` + `studio` + `mapedit` (one-way). `mapedit` does not reference builder; it locates the game root independently through `FileRole` / `Paths`.
- **External dependencies**: `<game root>\UTMT\{UndertaleModLib, Underanalyzer, Newtonsoft.Json, Magick.NET*}` (overridable with `NTL_UTMT_DIR`); `mapedit` is a Library and must be invoked through `ntl-gui.exe mapedit …` (it has no apphost).
- **Runtime data channel**: `<agent dir>\inbox|outbox|state.json|instances.json`; chapter scope writes to the game root's `Neutraled\agent`, root scope writes to `%LOCALAPPDATA%\DELTARUNE\Neutraled\agent`.
- **Dependency-inversion risk**: `mapedit`'s `DumpCode` / `VanillaCode` depend directly on UTMT's `UndertaleData` model, so an upstream UTMT upgrade would affect the editor as well; UTMT is currently a fixed-version directory (not NuGet) with no version lock file.

## 3. Issue List (Each Item Verified Against the Handoff Document)

### 3.1 Verification Results for Handoff Document §4.3 (T1–T7)

| ID | Original description | Verification conclusion | Evidence |
| --- | --- | --- | --- |
| T1 | B-side traversal for ch3–ch5 not done | **Still present (the scope needs correction)**: in the repository the B-side session data exists only for ch2 (several files) and ch4 (3 files, 13 KB range, partial probes); **ch3 and ch5 have no B-side data at all** | file list of `agentmode/traverse/data/` (`ch2-bside*.jsonl`, `ch4-bside*.jsonl`, no ch3/ch5) |
| T2 | Line search in English is unusable; the plan = scan `stringsetloc` | **Still present, but the plan description is inaccurate**: the English original is indeed in the dump code, but **not only in `stringsetloc`** — ch5 has 3,184 `stringsetloc` occurrences plus another 1,306 `c_msgsetloc`/`c_msgnextloc`; the target line is at `obj_town_mid_sans_w.gml:81` in `c_msgsetloc(0, "\\E0* Hey^1, are you the ice cream stand?/", "…_gml_50_0")`. The lang tables have been overwritten with Chinese (of ch5 `lang_en.json`'s 16,141 entries, 14,361 contain Chinese; searching all json under `chapter5_windows` for `ice cream stand` = **0 hits**) | grep + JSON statistics (§7) |
| T3 | ch1 lacks `assets.tsv`, so the spawn index is 0 and the vanilla code's numeric indexes are unreadable | **Still present**: `dump/ch1` has no `assets.tsv` (ch2–ch5 all have it); `%APPDATA%\Neutraled\mapedit\spawn-ch1.json` = 78 B empty table | directory check |
| T4 | Vanilla code export has no incremental mode | **Still present (by design)**: `vanilla/chN` exports the whole chapter, so replacing data.win requires re-exporting; currently only `vanilla/ch2` has been exported | `%APPDATA%\Neutraled\mapedit\vanilla` has only ch2 |
| T5 | `--make-bside` does not sync `dr.ini` | **Still present (pending a decision, not a defect)**: `BSide.cs` explicitly does not write `dr.ini`; the side effect is that the save UI's display name/time may disagree with this file | comments and implementation in `builder/BSide.cs` |
| T6 | 62 commits not pushed | **Resolved**: pushed, remote = `5f2fe7c` | `git ls-remote` |
| T7 | The 1.2.1 release package is a stale artifact | **Still present, and worse than the document describes** (see §4/H1): `release\Neutraled-1.2.1\install\ntl-gui.exe` = 64,123,791 B / 2026-11-18 17:50; `release\Neutraled-1.2.0\install\ntl-gui.exe` = 64,166,576 B / 2026-11-19 20:23 (**the most recent packaging landed in the 1.2.0 directory**); `bin\ntl-gui.exe` = 64,185,267 B / 22:05:20 (all three differ) | directory comparison |

### 3.2 Issues **Newly Found** This Round (not recorded, or recorded wrongly, in the handoff document)

| # | Finding | Basis |
| --- | --- | --- |
| N1 | **"the cache key does not include the api source" is wrong**. `Cache.SignatureRaw` already contains `api=ApiFingerprint()`, `fonts=`, `build=` (BuilderFingerprint), `game=` (Steam buildid + depot + backup data.win), `fast=`, `linebox=`, `extra=`, and each enabled mod's `Id@Version#ref/data.win(size@mtime)` ⇒ changing the api normally invalidates it automatically. The real meaning of `--force` is `skipAllowed=false` (force a rebuild, ignoring the cache) | `builder/Cache.cs:166-205`, `builder/Program.cs:2879` |
| N2 | **But the api fingerprint uses "file name + size + mtime" instead of a content hash** ⇒ when `git checkout` restores old mtimes, or a copy preserves timestamps, or the content changes while size and mtime are kept, **the old deployment output is silently reused** | `builder/Cache.cs:46-66` (`ApiFingerprint`) |
| N3 | **`tools/package.ps1` defaults to `-Version '1.1.0'`** (two versions behind), and the output directory name is decided entirely by that parameter with **no cross-check** against the csproj's `<Version>` ⇒ packaging without arguments produces a `Neutraled-1.1.0` directory; a wrong version number causes the directory drift of §4/H1 | `tools/package.ps1:9-14, 36` |
| N4 | **The release script deletes the same-named directory first**: `if (Test-Path $rel) { Remove-Item -Recurse -Force }` ⇒ if `-Version` is set wrongly, the previous output in that directory is wiped; re-packaging only install also deletes src along with it | `tools/package.ps1:45` |
| N5 | **None of the three data kinds (index/spawn/entities) has a generator inside the repository**: `index/README.md` points at `p4/tools/build_room_index.py` (which does not exist in the repository); `agentmode/traverse/spawnall.py` and `index/build_entities.py` exist only outside the repository under `Desktop\aiwork\out\Neutraled2\` ⇒ the data is not reproducible, and drift against data.win cannot be detected | file existence checks (all False: `p4/tools/…`, `tools/…`, `agentmode/traverse/spawnall.py`, `index/build_entities.py`) |
| N6 | **The agent investigation scripts hard-code this machine's absolute paths**: `agentmode/traverse/ntl.py:21` `GAME_ROOT = r"C:\\Program Files (x86)\\Steam\\steamapps\\common\\DELTARUNE"`; `agentmode/traverse/_cfg.py:10` hard-codes `C:\\Users\\doge_e\\AppData\\Local\\DELTARUNE\\Neutraled\\config.json` ⇒ they break immediately on another machine or drive | source code |
| N7 | **`MapeditSelfTest` is a single `Run()` method (3,156 lines)**, with no grouping and no `--filter`; although there are inner try/catch blocks, it **cannot run by topic or locate the failing group**; 17 `Note("SKIP …")` sites depend on fixture data, and only 1 SKIP occurred in this round's measurements | `MapeditSelfTest.cs:15-3171`; this round's self-test log |
| N8 | **There is no rule for the boundary of `index/entities.json` and `bin/`**: entities.json is neither committed nor ignored (`.gitignore` only mentions `faces/index.json`); `bin/ntl-gui.exe` is the user's only entry point yet is ignored (it must be overwritten by hand after a release, which is easy to forget) | `.gitignore`, the `bin` directory |
| N9 | **1.2.x has no tag**, so "which commit does the release package correspond to" cannot be traced from git (more dangerous combined with H1) | `git tag` |
| N10 | **The two index data sets use different room scopes**: the `rooms` array of `index/chN.json` **contains only rooms with dialogue** (137/260/224/307/229), 7–10 fewer than the all-room count of `stats.rooms` (147/278/246/328/252); `entities.json` and `spawn-chN.json` cover the instances/scripts of all rooms. In MER this can create the illusion that "the room has this instance, but the dialogue index cannot find that room" | measured `index/ch1..ch5.json` (`rooms.length` exactly equals `stats.withDialogue`); the `rooms` field of `spawn-chN.json` is 279/247/329/253 |

### 3.3 Re-Checking the Handoff Document's Other Conclusions

| Conclusion | Re-check |
| --- | --- |
| MER self-test 854 PASS / 0 FAIL | **Confirmed** (this round's actual run: 854 PASS, 0 FAIL, `MAPEDIT-TEST PASS`, exit 0, log 926 lines) |
| Build reproducible (Release, 0 errors) | **Confirmed** (this round's actual run: 0 errors / 57 warnings / 14.74 s incremental) |
| Snapshots overwrite Create-phase differences (B-side A/B must use `warp raw`) | **Confirmed**: `api/ntl_snap.gml:101-111` applies the whole `flags` table (when lengths differ only the intersection is filled) |
| Saves have backup and restore | **Confirmed**: `SaveGuard` (zip backup, `MaxBackups = 10`); `BSide` has the `--link-saves` junction and the `LiveSaveDir`/`IsSaveDirLinked` checks |
| Line search / dynamic spawn points / portraits delivered | **Confirmed** (`SpawnIndex`, `FaceMap`, `DialogueSearchDialog` are all inside `mapedit`; the self-test includes spawn assertions) |

## 4. Risk Grading (High / Medium / Low)

### High Risk (user-visible artifact errors or data/regression incidents)

| ID | Risk | Concrete basis | Impact |
| --- | --- | --- | --- |
| H1 | **Release artifacts are untraceable and a wrong package is easy to ship** | The same feature exists as 3 different exes: `bin` 64,185,267 (22:05), `release\Neutraled-1.2.0\install` 64,166,576 (20:23), `release\Neutraled-1.2.1\install` 64,123,791 (11-18). `package.ps1` defaults to `-Version 1.1.0`, the directory name is decided by the parameter with no check against the csproj, and packaging first runs `Remove-Item -Recurse` on the target directory; 1.2.x has no git tag | Users may get an old package missing features, and the corresponding commit cannot be traced from git afterwards; a mistaken re-packaging silently deletes the previous output |
| H2 | **`EditorForm.cs` is a single file of 7,137 lines / 246 methods / 50 fields** (no partial, no region) | The longest methods are `RebuildInspector` at 310 lines, `BuildMenu` at 305 lines and `BuildRightPanel` at 209 lines; the class simultaneously builds UI, dispatches commands, handles selection, batching, dialogs, the code workspace and menu registration | Any cross-feature change may break unrelated behavior; the 854 self-test assertions cover only UI-free logic, so **UI interaction regressions can only be found by hand** |
| H3 | **The three index data sets are not reproducible inside the repository** | `index/chN.json` (room→object→dialogue key), `entities.json` (cross-chapter reverse lookup) and `spawn-chN.json` (dynamic creation) are all produced by scripts outside the repository; the `p4/tools/build_room_index.py` that `index/README.md` points at does not exist | MER's "precise location" capability rests on data that may be out of date; after changing machine or data.win it cannot be rebuilt, and drift cannot be detected automatically |

### Medium Risk (maintenance cost, silent errors, non-reproducible conclusions)

| ID | Risk | Basis |
| --- | --- | --- |
| M1 | The self-test has no grouping and no `--filter`; everything is crammed into one 3,156-line method | `MapeditSelfTest.cs:15-3171`; on failure only the last message is visible, and a single topic cannot be run alone |
| M2 | The deployment cache fingerprint uses `size + mtime` instead of a content hash | `Cache.cs:46-66` (same for `ApiFingerprint`/`FontsFingerprint`); when `git checkout` restores mtimes or a copy preserves timestamps, "the content changed but the signature did not" ⇒ the old output is silently reused |
| M3 | The agent investigation scripts hard-code local paths, so the conclusions are not reproducible | `traverse/ntl.py:21` (absolute GAME_ROOT), `traverse/_cfg.py:10` (hard-coded `C:\Users\doge_e\...`) |
| M4 | Snapshots overwrite the whole `flag` table, masking Create-phase differences | `api/ntl_snap.gml:101-111`; the correct usage (`warp raw` + explicit `flag` setting) is written only in `docs/BSIDE_AB_TEST.md` and is not emphasized in the command help — misuse leads to the false conclusion "A/B shows no difference" |
| M5 | Documentation and code disagree (3 places) | ① "the cache key does not include the api source" contradicts `Cache.cs:170`; ② the English search plan mentions only `stringsetloc`, while there are also 1,306 `c_msgsetloc`/`c_msgnextloc` occurrences; ③ `HANDOFF_AI.md`'s "854 is the current lower bound" is supported by measurements, but the historical PASS numbers (845/829/743) are scattered across old documents/commit messages with no single baseline file |

### Low Risk (tidiness, readability, maintainability)

| ID | Risk | Basis |
| --- | --- | --- |
| L1 | `index/entities.json` (4.98 MB) is neither committed nor ignored | `.gitignore` covers only `faces/index.json`; an accidental commit would bloat the repository |
| L2 | `docs/` has 29 md files with no index page, including four large ones of 80–230 KB (MANAGE 102 KB / MER_Loenn_GAP 88 KB / PIPELINE 79 KB / SURVEY_FULL 230 KB) | Newcomers / an AI cannot quickly decide which one to read |
| L3 | The ch1 dump lacks `assets.tsv` and `spawn-ch1.json` is an empty table | `dump/ch1` directory check |
| L4 | 1.2.x has no tag | `git tag` only goes up to `v1.0.7` |
| L5 | 57 build warnings (CA1416 platform analysis, CS1998 async without await, etc., mostly pre-existing) | this build's output; not blocking, but they mask new warnings |

## 5. Suggested Improvement Order (with dependencies, effort and verification)

### P1 — Release-Chain Reliability (suggested first)
- **What to do**: add a check to `package.ps1` that "`-Version` must equal the `<Version>` read from the csproj"; make the default read from the csproj; after packaging, self-check that `install\ntl-gui.exe --version` and `bin\ntl-gui.exe` have the same byte size; re-pack 1.2.1 (output to `release\Neutraled-1.2.1`); overwrite `bin\ntl-gui.exe`; tag the current commit `v1.2.1`.
- **Benefit**: eliminates H1; the package users get matches `bin`; releases become traceable.
- **Risk**: low (only tool scripts and artifacts change, no business code); note that `package.ps1` must keep its UTF-8 BOM, otherwise the parser reports a bogus syntax error (a historical lesson).
- **Effort**: 0.5–1 hour.
- **Verification**: the output of `release\Neutraled-1.2.1\install\ntl-gui.exe --version` contains `1.2.1`; the byte size equals that of `bin\ntl-gui.exe`; `git tag --list v1.2.1` produces output; the file counts under `index`/`src` match the previous ones (about 1012).

### P2 — Documentation-Code Consistency + Reproducible Indexes
- **What to do**: ① fix `HANDOFF_AI.md` §2.4 (the cache signature already includes the api fingerprint, and the meaning of `--force` is "do not allow skipping") and §7.1③ (the English originals also require scanning `c_msgsetloc`/`c_msgnextloc`); ② commit the three generators (`tools/index/build_room_index.py`, `tools/index/spawnall.py`, `tools/index/build_entities.py`) and write `sourceDataWin` (SHA256) and `generatedAt` into the head of the generated files; ③ change `index/README.md` to commands that can be run inside the repository; ④ add drift checks to `chN.json`/`spawn-chN.json`/`entities.json` (when MER opens, compare the data.win fingerprint and show a notice in the UI when they differ).
- **Benefit**: eliminates H3 and M5; MER's location capability becomes "rebuildable and verifiable".
- **Risk**: medium (new data fields and notice logic touching the `SpawnIndex`/`index` read paths); old data must still be readable (backward compatibility).
- **Effort**: 2–3 hours.
- **Verification**: after the scripts are committed, regenerate from a clean checkout and align every item with the existing values — `index/chN.json`: `stats.rooms` = 147/278/246/328/252, `rooms.length` (dialogue rooms only) = 137/260/224/307/229; `spawn-chN.json`: `sites` = 0/2870/3337/3620/3526, `objects` = 0/1338/1738/1582/1741; `entities.json`: `objects` = 2394, `generatedAt` updated and the head contains the data.win sha; MER opens the old data without errors.

### P3 — Groupable Self-Test (a prerequisite for the H2 refactor)
- **What to do**: add `--list-groups` and `--filter <group>` to `mapedit-test`; extract `Run()` by topic into `static void Group_*` methods (edit/tiles/batch/dialogue/portraits/code/index), **without changing the assertions**.
- **Benefit**: eliminates M1; when `EditorForm` is split later a single topic can be verified quickly; failure location goes from "read 900 lines of output" to "run one group".
- **Risk**: medium (moving assertions easily misses scoped variables; migrate group by group against 854 PASS); no production code changes.
- **Effort**: 2–4 hours (mechanical migration + per-group verification).
- **Verification**: the default full run is still 854 PASS / 0 FAIL; `--filter codews` prints only that group and passes; `--list-groups` lists 7 groups; the per-group runs sum to 854.

### Dependencies

```
P1 (release)      no dependencies, can be done immediately
P2 (docs+index)   no dependencies; but if the "drift check" is to read the data.win fingerprint, it is best shipped with the new package after P1
P3 (self-test grouping)  no dependencies; a prerequisite for the future H2 refactor, but does not block P1/P2
```

## 6. Items Needing a User Decision

| # | Item | Options |
| --- | --- | --- |
| D1 | Whether to restore the 39 mods in `mods.off/` | ① restore them to `mods/` (changes the user's current mod state) ② keep the status quo ③ restore only a specified few |
| D2 | Whether `--make-bside` should sync `[G_ch_slot]` in `dr.ini` | ① sync (the save UI displays consistently) ② do not sync (keep "only the save file changes") ③ add a switch, off by default |
| D3 | Whether to re-run the ch1 dump to add `assets.tsv` | ① re-run (unlocks the ch1 spawn index and vanilla code readability) ② do not do it (ch1 stays as it is) |
| D4 | tag strategy | ① tag only `v1.2.1` ② also add historical 1.1.x/1.2.x tags ③ tag nothing |
| D5 | Version control of `index/entities.json` and `bin/ntl-gui.exe` | ① commit entities + add a release check for bin ② add entities to `.gitignore` ③ keep the status quo |
| D6 | Whether phase two is authorized to split `EditorForm` / group the self-test | ① do only P1/P2 ② add P3 ③ additionally split `EditorForm` (needs a separate plan) |

## 7. Commands Actually Run, Test Results and Evidence

### 7.1 Commands Actually Run (all read-only or build/test; no business code changed, no saves or mods touched)

```
git log --oneline -5 ; git status --porcelain ; git status -sb ; git tag --list ; git ls-remote origin refs/heads/main
dotnet build gui\Neutraled.Gui.csproj -c Release      # $env:DOTNET_ROOT=C:\Users\doge_e\.dotnet
dotnet gui\bin\Release\net9.0-windows\ntl-gui.dll mapedit mapedit-test <chapter1_windows\data.win> <mer-audit temp dir>
grep: EditorForm.cs structure / MapeditSelfTest structure / Injector cache / Cache signature / Program --force / BSide junction / ntl_snap flags
grep + Node JSON statistics: language makeup of chapterN_windows\lang\*.json; structure of index\ch2.json; dump/chN directory completeness
file existence checks: p4/tools/build_room_index.py / tools/build_room_index.py / agentmode/traverse/spawnall.py / index/build_entities.py
directory comparison: byte size and mtime of release\Neutraled-{1.2.0,1.2.1}\install\ntl-gui.exe
```

### 7.2 Test Results (actually run this time, not historical numbers)

| Item | Result |
| --- | --- |
| Release build | **exit 0**; 0 errors / 57 warnings / 14.74 s (incremental) |
| MER self-test | **854 PASS / 0 FAIL**; last line `MAPEDIT-TEST PASS`; `TEST_EXIT=0`; 926 output lines; **SKIP=1** (`roomref14 ch4: room_dw_church_darkbell is missing from the data; the assertion that resolves a numeric index back to a room did not run`) |
| CLI catalog audit | **Passed**: `bin\ntl-gui.exe --help --audit` → `CliCatalog.Known: 224 / CliCatalogDetails: 224 / --help default view covers 224/224 / result: catalog complete ✓`, exit 0 |
| Release package | **Not re-packaged** (artifacts left untouched per the constraints); only a directory comparison was done |

### 7.3 Evidence Files

```
self-test log      C:\Users\doge_e\Desktop\aiwork\out\Neutraled2\mer-audit-selftest.log (926 lines)
self-test temp     C:\Users\doge_e\Desktop\aiwork\out\Neutraled2\mer-audit\ (fixtures cleaned up after the test)
index data         Neutraled\index\{ch1..ch5,entities}.json
spawn data         %APPDATA%\Neutraled\mapedit\spawn-ch1..ch5.json
dump               C:\Users\doge_e\Desktop\aiwork\out\Neutraled2\agentmode\dump\ch1..ch5
B-side data        Neutraled\agentmode\traverse\data\*bside*
release packages   C:\Users\doge_e\Desktop\aiwork\out\Neutraled2\release\Neutraled-{1.0.8..1.2.1}
```

### 7.4 What This Report Did **Not** Verify (explicitly marked, not treated as fact)

- The per-room numbers in `docs/SURVEY_FULL.md` (230 KB) were not re-checked; only the historical figures "1257 rooms on the normal route, 1083 ok" are relied upon;
- Whether the exe in `release\Neutraled-1.2.0\install` really includes all 1.2.1 features was not verified item by item (judged only by size/mtime);
- The content and compatibility of each of the 39 mods in `mods.off/` were not checked;
- The duration of a full clean build (after deleting obj/bin) was not measured (this round was a 14.74 s incremental build).

## 8. The 1–3 Small Tasks Suggested for the Next Phase

**Task A: fix the release chain and ship the official 1.2.1 package** (corresponds to P1)
- Deliverables: `package.ps1` version check + arguments defaulting to the csproj values + full output; re-pack `release\Neutraled-1.2.1`; overwrite `bin\ntl-gui.exe`; `git tag v1.2.1` and push.
- Acceptance: `install\ntl-gui.exe --version` = 1.2.1; the exe byte size in `install` equals the one in `bin`; `git ls-remote --tags origin | Select-String v1.2.1` matches.

**Task B: commit the index generators + embed the data.win fingerprint in the data** (corresponds to the first half of P2)
- Deliverables: `tools/index/{build_room_index.py, spawnall.py, build_entities.py}`; the generated files write `sourceDataWin.sha256` and `generatedAt`; `index/README.md` becomes in-repository commands; `.gitignore` states the policy for `index/entities.json` (per D5).
- Acceptance: re-run from a clean checkout; `stats.rooms` (147/278/246/328/252), `rooms.length` (137/260/224/307/229), `spawn-ch5.sites` (3,526) and `entities.objects` (2,394) match the existing data; the head of `entities.json` contains the data.win sha.

**Task C: groupable self-test** (corresponds to P3)
- Deliverables: `--list-groups` / `--filter <group>`; `Run()` split into 7 `Group_*` methods (assertions unchanged).
- Acceptance: the default full run is 854 PASS / 0 FAIL; `--filter codews` runs only that group and passes; the sum of the groups = 854.

> The three do not block each other and can be done in the order A → B → C; only after C is done does it make sense to discuss a plan for splitting `EditorForm` (H2, which needs its own project and is not recommended to start now).
