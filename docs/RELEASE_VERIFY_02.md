# DSH task 02 · release-pipeline fix and 1.2.1 candidate-package verification report

- Task: DSH task 02 (based on `docs/AUDIT_01.md`, fixing only the release pipeline, no broad refactor)
- Executed: 2026-11-19 (Asia/Shanghai)
- Conclusion: **the candidate package passed all verification; neither the official release directory nor `bin\ntl-gui.exe` was modified; the changes are limited to `tools/package.ps1` + this report; a local commit was created, nothing pushed, no tag.**
- Environment: Windows NT 10.0.26300.0 / Windows PowerShell 5.1.26100.9818 / .NET SDK 9.0.320 (`C:\Users\doge_e\.dotnet\dotnet.exe`, requires `DOTNET_ROOT` + `DOTNET_MULTILEVEL_LOOKUP=0`)

---

## 1. Git state at the start and at the end

| Point in time | Branch | HEAD | Workspace |
| --- | --- | --- | --- |
| At the start of the task | `main` (`## main...origin/main`) | `ffd23e1` | `?? index/entities.json` (untracked generated file, untouched) |
| At the end of the task | `main` | This report's commit (parent `ffd23e1`) | Only `?? index/entities.json` remains |

This is one commit away from the baseline `5f2fe7c` recorded in the audit report: that commit is the audit report itself (`ffd23e1`), and **the source is unchanged**, so work continued according to the audit conclusions; no separate discrepancy report was needed.

Commit history (at the start of the task):

    ffd23e1 docs(audit): task 01 status audit report (T1-T7 checked / H1-H3 risks / D1-D6 open decisions / task A-C recommendations)
    5f2fe7c docs(handoff): sync push results and release-package status, reorder follow-up priorities
    17e7f24 docs(handoff): add project handoff report for AI collaboration

## 2. List of modified files

| File | Change | Description |
| --- | --- | --- |
| `tools/package.ps1` | 226 lines (+226 / −122) | Version source changed to the project files, cross-validation of the four projects' versions, explicit `-Version` validation, path guard rails, staging + swap atomic release, rollback on failure, `--version` self-check, new `-NoVerify` / `-KeepStage` |
| `docs/RELEASE_VERIFY_02.md` | New (this file) | Verification report |

**Unchanged**: any business code (sources of api / builder / gui / mapedit / studio), `bin\ntl-gui.exe`, `release\Neutraled-1.2.1`, saves and `mods/ mods.off/`, git tags.

## 3. Packaging commands and actual results

Common invocation (all actually run under Windows PowerShell 5.1):

    powershell -NoProfile -ExecutionPolicy Bypass -File tools\package.ps1 -Out <output root> [remaining args]

Candidate-package output root: `C:\Users\doge_e\Desktop\aiwork\out\Neutraled2\candidate-02\release` (**a separate directory, not the official release directory**).

| # | Command | Exit code | Result |
| --- | --- | --- | --- |
| 1 | `-Out <candidate>` | 0 | First success, 22.3 s (including incremental publish) |
| 2 | `-Out <candidate>` | 0 | Success, printed `[swap] previous artifact kept as: ...\Neutraled-1.2.1.bak-20261119-225025`, 14.5 s |
| 3 | `-Out <candidate>` | 0 | Success, old `.bak` automatically cleaned up leaving only the newest one, 14.5 s |
| 4 | `-Out <candidate> -Version 1.1.0` | 1 | Packaging refused, no file written (see §8 tests A/B for details) |
| 5 | `-Out <candidate> -NoPublish` | 1 | Build-failure path, old artifact untouched, staging cleaned up automatically (§8 test C) |

Afterwards the candidate-package directory contains: `Neutraled-1.2.1` (the valid artifact) and `Neutraled-1.2.1.bak-20261119-225131` (the previous backup directory). No `.staging-*` leftovers.

## 4. Version consistency verification

**Project declarations (the default version source)**: the `<Version>` of `gui\Neutraled.Gui.csproj`, `builder\Neutraled.Builder.csproj`, `studio\Neutraled.Studio.csproj` and `mapedit\src\ntl-mapedit\ntl-mapedit.csproj` are all **1.2.1**; the script enforces that all four agree and otherwise refuses to package.

- When `-Version` is not passed the script prints: `version : 1.2.1   [project file (gui\Neutraled.Gui.csproj, all four projects agree)]`
- Passing `-Version 1.1.0` explicitly: `[package] -Version 1.1.0 does not match the declared project version 1.2.1 (packaging refused, no file changed)`, exit 1.
- `sdk\Neutraled.PluginSdk\*.csproj` being `1.0.1` (a different product line) and `builder`'s `AssemblyVersion` (`1.0.1.0`, a historical exception) **do not participate** in the validation; this is expected.
- The candidate package's `README.txt` version line is `Neutraled 1.2.1 — …`.

**Version query actually run against the candidate exe** (`install\ntl-gui.exe --version`, exit 0):

    Game root: <candidate install directory>
    Neutraled 1.2.1  (API 1.1.1)
      no game directory detected: use --game "<game directory>" to specify one, then check the game version

The packaging script also runs the same query automatically and asserts it with the **whole-line regex** `^\s*Neutraled\s+1\.2\.1(\s|$)`; it prints `[verify] --version OK: Neutraled 1.2.1  (API 1.1.1)`; a mismatch fails the whole package (preventing a false pass caused by a version number appearing in the path).

## 5. Build-artifact consistency and the cause of the `bin\ntl-gui.exe` difference

| Object | Length | SHA256 | ProductVersion (embedded commit) | mtime |
| --- | --- | --- | --- | --- |
| Candidate-package exe (this value for all three builds) | 64,185,262 | `FD3F08DF6E5548950930B265F10326C2AB6AFC1A5912F24C6CD0BC8590380DB7` | `1.2.1+ffd23e186f84bb76a6b1110a93d8f574acedf109` | At packaging time |
| Current `bin\ntl-gui.exe` | 64,185,267 | `2CFC206B17B7786D855D04E0C86336CAF99C309FA38CE3D8C22561DED0E71848` | `1.2.1+fe833641772a033424849ec7e816888fd5a73611` | 2026-11-19 22:05:20 |
| Official `release\Neutraled-1.2.1\install\ntl-gui.exe` | 64,123,791 | `A6C94F73A20D765CAB27AFC6B797D163370739D87D6DA7D68EF0DB783E9D4CAF` | `1.2.1+8b44d43687b07e4685e7574e12a964c0b9c45456` | 2026-11-18 17:50:31 |

**Conclusion: the three are not from the same build; the differences are explainable and not random.**

1. **Builds from the same HEAD are deterministic**: packaging the same source three times in a row gives exactly the same candidate exe length and SHA256 (`FD3F08DF…`), so the differences do not come from build randomness.
2. **The ProductVersion suffix is the git commit (SourceRevisionId)**: candidate = `ffd23e1` (current HEAD); `bin` = `fe83364` (an earlier commit, the "code workspace" one); official package = `8b44d43` (earlier still). ⇒ `bin\ntl-gui.exe` is the **artifact of an old commit** and is not the same build as the current source; the 5-byte difference (64,185,267 vs 64,185,262) comes from the embedded version string and single-file bundle compression differences.
3. The official package differs from the candidate by 61,471 bytes: the official package embeds an earlier commit, has 23 fewer source files and 19 more example mods (see §6), so the sizes are not directly comparable.

> Per the task requirement "identity must not be inferred from matching size alone": the verdict here is based on SHA256 + the commit embedded in ProductVersion, not on file size.

## 6. Candidate-package integrity, contents and differences

Candidate-package structure (`Neutraled-1.2.1\`):

- `install\`: **4 files / 61.25 MB** — `ntl-gui.exe` 64,185,262 + `web\app.js` 31,766 + `web\index.html` 1,273 + `web\style.css` 6,872
- `src\`: **1020 files / 26.78 MB** (api 414 files / 409 `.gml` files, docs 31, mapedit 91, builder 122, gui 9, studio 6, tools 24, lang 4, etc.)
- A top-level `README.txt`
- Total for the directory: **92,306,680 B**

**Per-file content differences** against the official `release\Neutraled-1.2.1` (1021 files / 92,629,435 B):

- **23 more files**: 5 in api (`ntl_agent_walk.gml`, `ntl_agent_walk_tick.gml`, `ntl_face_draw.gml`, `ntl_face_read.gml`, `ntl_face_scan.gml`), 7 in docs (`AUDIT_01.md`, `CODE_OVERRIDE.md`, `FACE_OVERRIDE.md`, `HANDOFF_AI.md`, `MER_CODE_WORKSPACE.md`, `MER_PLAINLANG.md`, `MER_TRANSLATION.md`), 11 in mapedit (`CodeEditor.cs`, `CodeSyntax.cs`, `CodeTextEditor.cs`, `CodeWorkspace.cs`, `FaceMap.cs`, `FaceOverrides.cs`, `FacePickerDialog.cs`, `HumanText.cs`, `SpawnIndex.cs`, `StoryScript.cs`, `StoryScriptDialog.cs`) — all sources/docs added after the official package, as expected.
- **19 fewer files**: all are example mods under `src\mods\{ExampleMod,HookExample,InteropA,InteropB}\...`. Reason: `tools/package.ps1` copies only those 4 example directories, while the repository's `Neutraled\mods\` currently has only 1 subdirectory left (the other 39 are in `mods.off\`). ⇒ **if the candidate package replaces the official package later, the example mods currently in the official package will disappear** (see §8 item 5).
- Neither package **contains** `index\` or `agentmode\` (`$copyDirs` never included them; this is by design, not something missing this time).

## 7. The official release directory stays unchanged (evidence)

Re-checked the official directory after three packagings + two failure tests (read-only throughout):

    official exe  len=64123791  sha=A6C94F73A20D765C…  mtime=2026-11-18 17:50:31
    official PV   1.2.1+8b44d43687b07e4685e7574e12a964c0b9c45456
    official files=1021  bytes=92629435  root mtime=2026-11-18 17:50:34

**Completely identical** to the baseline at the start of the task (length, SHA256, ProductVersion, file count, total bytes and directory timestamp all unchanged). `bin\ntl-gui.exe` is still the `2CFC206B…` from 2026-11-19 22:05:20, not overwritten.

## 8. Safety-path regression tests (every one actually run)

| # | Scenario | Setup | Expected | Actual |
| --- | --- | --- | --- | --- |
| A | Target directory **already exists**, wrong version passed | `-Version 1.1.0` (candidate `Neutraled-1.2.1` already exists) | Fail before any delete or write | exit 1; message `[package] -Version 1.1.0 does not match the declared project version 1.2.1 (packaging refused, no file changed)`; the candidate exe SHA and the directory mtime are both unchanged; 0 `.staging-*` leftovers |
| B | Target directory **does not exist**, wrong version passed | Same as A but with an empty candidate root | Create no directory at all | exit 1; the candidate root was not created |
| C | Build failure | `-NoPublish` (install produces no exe) | Fail and clean up, old artifact untouched | exit 1; `[package] installer not found: <stage>\install\ntl-gui.exe`; candidate exe SHA unchanged; 0 `.staging-*` leftovers (only kept with `-KeepStage`) |
| D | Atomic swap and backup | Package twice in a row | The old artifact is renamed and kept, not deleted | `[swap] previous artifact kept as: ...\Neutraled-1.2.1.bak-20261119-225025`; after the third run only the newest `.bak-20261119-225131` remains |
| E | Version self-check anti-spoofing | The staging path name contains `1.2.1` | Cannot be fooled by "a version number appears in the path" | Uses a whole-line regex to match the first version line of `--version`, printing `[verify] --version OK` |
| F | UTF-8 BOM and syntax | Write the BOM back after modifying | The target PowerShell can parse and run it | File header `EF BB BF`; `[Parser]::ParseFile` reports 0 parse errors; all tests ran successfully under Windows PowerShell 5.1 |

## 9. Known issues and unverified items

1. **Only the newest `.bak` is kept**: this is a trade-off for "safe repeated execution" (avoiding unbounded growth of the release root), not a defect; a longer history needs a separate archive directory.
2. **The `--version` self-check treats the staging directory as the game root**: the command currently has no side effects, so it is safe; if it ever writes files (e.g. a cache), it would pollute the staging directory, so validation would need `--game` pointing at the real game directory beforehand or a purely in-memory check.
3. **`-Flavor trim` was not verified**: trim cuts the `System.Text.Json` reflection dependency and was historically judged unusable; the script keeps the warning text, but it was not actually run this time.
4. **Not re-verified on a clean checkout**: the build depends on external DLLs such as `<game root>\UTMT\UndertaleModLib.dll` (can be overridden with `NTL_UTMT_DIR`); verification so far is only in the existing workspace.
5. **Example mods are lost when the official package is replaced** (§6): before replacing, copy the `src\mods\` examples from the official package back, or restore the examples from `mods.off\` into the repository.
6. **Only 3 web asset files inside install**: consistent with the official package; these are the actual dependencies of the current GUI, not an omission.

## 10. Next steps (only after the owner confirms)

Under the task's "pause conditions", the following actions **have not been executed**:

1. Overwrite `Neutraled\bin\ntl-gui.exe` with the candidate package's `install\ntl-gui.exe` (it is still the artifact of the old commit `fe83364`).
2. Replace the official release directory `release\Neutraled-1.2.1` with the candidate package (handle the example mods of §9 item 5 first).
3. Create and push the `v1.2.1` tag, and push the commits to the remote.

Suggested order: confirm this report first → then overwrite `bin` (smallest, reversible) → then replace the official directory and restore the example mods → finally create the tag.
