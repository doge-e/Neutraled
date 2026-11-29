# Reliability maintenance sprint report (RELIABILITY_SPRINT)

> Task: make Neutraled more reliable, easier to verify and easier to maintain (no new features).
> Date: 2026-11-20 · Branch: main · This round's commit: `6f2ddce` (not pushed, no tag)
> Conclusion: **2 correctness defects confirmed and fixed** (the deployment cache fingerprint failed in both the release layout and the development layout),
> each with a reproducible isolated regression test; the official release artifact, user saves, Mods and index data are all unchanged.

---

## 1. Baseline and workspace state

| Item | Value |
|---|---|
| Repository | `C:\Program Files (x86)\Steam\steamapps\common\DELTARUNE\Neutraled` |
| Branch / starting HEAD | `main` / `1374204` (task 03: release-replacement failure recovery) |
| origin/main (local reference) | `ffd23e1`, local ahead by 2 (remote not fetched) |
| Workspace before the task | Only `?? index/entities.json` (pre-existing, read-only) |
| Toolchain | dotnet **9.0.320** (`C:\Users\doge_e\.dotnet`, requires `DOTNET_ROOT`) |
| Protected baseline (before → after) | `bin\ntl-gui.exe` 64,185,267 B / `2CFC206B17B7786D` → **unchanged** |
| Official release directory | `…\release\Neutraled-1.2.1` 1021 files / 92,629,435 B → **unchanged** |

Protected user data check (measured after the task): `index\entities.json` 4,976,971 B (mtime 11-18 14:15, unchanged),
`mods/` 1 directory + `mods.off/` 39 directories (unchanged), `%LOCALAPPDATA%\DELTARUNE\filech*` 36 files 678,258 B (untouched).

## 2. Candidate issues reviewed and why they were prioritised

| # | Candidate | Verdict | Why this priority |
|---|---|---|---|
| A | In the release/install layout the `api=`/`fonts=` fingerprints are always `noapi`/`nofonts` | **Confirmed defect, fixed** | After changing `api/*.gml` or a font pack the deployment signature does not change ⇒ `--launch`/`--deploy` **silently reuse the old cache** and run the old API; users double-click `bin\ntl-gui.exe` every day, hit it without noticing, and can only work around it with `--force` |
| B | In the development layout the `build=` fingerprint points only at `dotnet.exe` (or counts only the entry assembly) | **Confirmed defect, fixed** | After changing deployment/injection logic such as `builder/Injector.cs` the signature does not change ⇒ the old injection patch is silently used; developers change code and it does not take effect, making diagnosis extremely costly |
| C | The `AssetRoot()` criterion (contains `api` + a sibling `builder/fonts/lang`) may match an unrelated directory | Accepted after evaluation | Nearest-first upward from the exe directory, at most 8 levels; a false hit would require forging a structure with the same names, which is extremely unlikely; there is a fallback path |
| D | N2/M2 in `docs/AUDIT_01.md`: the api fingerprint uses "size + time" instead of a content hash | **Explicitly not changing** | Switching to a hash would force a full redeployment after every `git checkout`; a real trigger requires the unusual operation of "copying files while preserving timestamps", so the payoff is low and the risk high |
| E | Release-script swap rollback (just fixed in task 03) | Re-reviewed, no new problems | `tools/package.ps1` now uses staging + `.bak-<ts>` + restore verification + keeping all recoverable content on failure |

## 3. Files / reason / effect for each change

### Change 1 — asset root location (defect A)
- File: `builder/Cache.cs`
- Reason: `ApiFingerprint()` / `FontsFingerprint()` used
  `Path.Combine(AppContext.BaseDirectory, "..","..","..","..","api")`, which only holds for the development layout
  `<Neutraled>\gui\bin\Release\net9.0-windows\`; for the release/install layout
  `<Neutraled>\bin\ntl-gui.exe`, going up 4 levels gives `C:\Program Files (x86)\Steam\steamapps\api` (which does not exist).
- Change: added `private static string? AssetRoot()` — walk up to 8 levels from `AppContext.BaseDirectory`,
  find a directory that "contains an `api` subdirectory and has one of `builder`/`fonts`/`lang` at the same level"; return it when found,
  otherwise `null` (falling back to the old "up 4 levels" behaviour). Both fingerprint functions now prefer `AssetRoot()`.
- **The public signature is unchanged**; the call sites (`api=`/`fonts=` in `SignatureRaw`, the `--cache-check` display) were not touched.

### Change 2 — builder fingerprint (defect B)
- File: `builder/Cache.cs`
- Reason: `BuilderFingerprint()` used `Environment.ProcessPath`; under the development layout
  (`dotnet ntl-gui.dll`) it points at `dotnet.exe` (fixed length/mtime). **And** even switching to the entry assembly would not help:
  the entry is `ntl-gui.dll` (179 KB, rarely rebuilt) while the real deployment/injection logic lives in `ntl-builder.dll` (1.6 MB).
- Change: now includes the `length@mtime` of both the "entry assembly" and "this assembly (`typeof(Cache).Assembly`)",
  joined with `|`; if neither can be obtained it falls back to `Environment.ProcessPath` (for single-file publish `Location` is empty ⇒ same behaviour as before).

### Changes 3 / 4 — two isolated regression tests (new)
- `tools/cache-asset-root-test.ps1` (T1–T5): copies the dev artifacts + `api/` + `fonts/` into `%TEMP%`
  to build a simulated release layout, and asserts that the fingerprint is not `noapi`, matches dev, changes when an api file changes, and degrades when it is missing.
- `tools/cache-build-fp-test.ps1` (S1/S2/S2b/S3): only changes the mtime of `ntl-gui.dll` / `ntl-builder.dll`
  (content untouched), asserts that the state signature changes, then restores and asserts it returns to the baseline.
- Neither script **touches the real cache or the official release artifacts** (gameRoot uses `%TEMP%`); exit codes are 0/1/2.

## 4. Behaviour differences before and after the fix

| Scenario | Before the fix | After the fix |
|---|---|---|
| `api fingerprint` of `--cache-check` in the release layout | `noapi` | `685abc4d36f9cdfc` (matches dev) |
| `fonts fingerprint` in the release layout | `nofonts` | A normal hash |
| After changing `api/*.gml` (release layout) | Signature unchanged ⇒ silently reuses the old cache | Signature changes ⇒ redeploys automatically |
| After rebuilding `builder/*.cs` in the dev layout | Signature unchanged (`dotnet.exe` is fixed / only `ntl-gui.dll` was considered) | Signature changes (`ntl-builder.dll` is now in the signature) |
| Dev-layout state signature | `686d78bbf434742d` | `6b9531fdc27cd3ca` (definition changed, as expected) |
| `api/` directory missing | `noapi`, exit 0 | Unchanged (guarded by T5) |
| Single-file publish | Uses the release exe fingerprint | Unchanged (`Location` empty ⇒ falls back to `ProcessPath`) |

⚠️ **Important boundary**: this round **did not repackage** (the task explicitly forbids overwriting `bin\ntl-gui.exe` and the official release directory),
so the existing `bin\ntl-gui.exe` (`2CFC206B…`) and the official package's `install\ntl-gui.exe` **still contain the old logic**;
the fix only reaches users after the next packaging. This is listed under "unfinished work".

## 5. Test commands and actual results

| Command | Before the fix | After the fix |
|---|---|---|
| `dotnet build gui\Neutraled.Gui.csproj -c Release` | — | **0 errors** / 39 warnings (all pre-existing) |
| `dotnet build builder\Neutraled.Builder.csproj -c Release` | — | **0 errors** / 0 warnings |
| `powershell -File tools\cache-asset-root-test.ps1` | T1 PASS, **T2/T3/T4 FAIL** (api=noapi) → exit 1 | **T1–T5 all PASS** → exit 0 |
| `powershell -File tools\cache-build-fp-test.ps1` | S1 PASS, **S2 FAIL** (base=touched) → exit 1 | **S1/S2/S2b/S3 all PASS** → exit 0 |

Key measured values:
- Asset root: `dev api=685abc4d36f9cdfc`, `pub api=685abc4d36f9cdfc`, `7b4c738a723fc2ea` after changing a file, `noapi` when missing.
- Builder fingerprint: `base=6b9531fdc27cd3ca` → touch `ntl-gui.dll` = `1d15514cd6d68b0f` → touch `ntl-builder.dll` = `cc094d960e6668e2` → restore = baseline.
- **Not performed**: the full `tools/verify-all.ps1` verification (it deploys and launches the game, beyond this task's boundary), and a single-file publish test (requires packaging, which is forbidden).

## 6. Code-review findings, known risks, uncovered scenarios

**Problems found and fixed during review (self-correction)**
- The **first version of change 2 only counted the entry assembly**; after actually running `touch ntl-builder.dll` the signature **still did not change** ⇒ the defect was not really fixed;
  it was then extended to "entry + this assembly", and the S2b assertion was added to the tests. This is exactly the value of the independent review in Phase 3.
- Editing accident: after editing a `.ps1` the UTF-8 BOM was lost (PowerShell 5.1 decoded it as ANSI, producing mojibake and parse errors);
  the BOM was restored at byte level and `[Parser]::ParseFile` verified 0 errors. **Lesson: editing a repo .ps1 must preserve the BOM**.

**Known risks**
- The `AssetRoot()` criterion may false-match "an unrelated directory that happens to contain api/ and has lang/ at the same level"; the probability is low, and the nearest-first upward search from the exe applies.
- `AssetRoot()` is not cached in-process, so each chapter deployment performs a few extra `Directory.Exists` calls (microseconds, negligible).
- The signature definition changed ⇒ the **first** `--launch`/`--deploy` after upgrading redeploys once (a safe direction, as expected).

**Not covered**
- The single-file publish path where `Assembly.Location` is empty was reasoned about in code only, not measured (requires packaging).
- `AssetRoot()` behaviour with restricted permissions / across volumes is untested (there is `try/catch` and a fallback).
- N2/M2 in `docs/AUDIT_01.md` (content hash) remains a known limitation.

## 7. Local commit record and final workspace state

```
6f2ddce fix(cache): deployment-signature api/fonts/build fingerprints diverge between release and dev layouts
        builder/Cache.cs                |  75 ++++++++++++--
        tools/cache-asset-root-test.ps1 | 131 +++++++++++++++++++++
        tools/cache-build-fp-test.ps1   | 119 +++++++++++++++++
        3 files changed, 325 insertions(+), 8 deletions(-)
1374204 fix(tools): automatically restore the original official directory when the release swap fails… (task 03, not pushed)
```

Final workspace: `?? index/entities.json` (pre-existing, read-only, not committed).
**Not pushed to the remote, no tag created.**

## 8. Unfinished work and the most valuable tasks for the next round

1. **Repackage and overwrite `bin\ntl-gui.exe`** (forbidden this round): so that the fixes for defects A/B actually reach users;
   after packaging, run `--cache-check` once to confirm the release layout prints a 16-character api fingerprint.
2. Hook the two regression tests into `tools/verify-all.ps1` so that routine verification automatically covers the cache fingerprints.
3. (Optional, needs a trade-off) N2/M2: switching the api fingerprint to a "content hash" also requires solving the forced redeployment
   caused by mtime changes after `git checkout`; suggest evaluating it as a separate task.
4. The N1 conclusion in `docs/AUDIT_01.md` ("changing api normally invalidates the cache automatically") should be annotated: **it only holds in the development layout**;
   the release layout is already fixed by `6f2ddce`.

## 9. Protective confirmation (measured after the task)

- `bin\ntl-gui.exe`: 64,185,267 B / `2CFC206B17B7786D` — **identical to before the task, not overwritten**.
- Official release directory `…\release\Neutraled-1.2.1`: 1021 files / 92,629,435 B, `install\ntl-gui.exe`
  64,123,791 B (mtime 11-18 09:50) — **unmodified, not replaced**.
- `mods/` (1 directory), `mods.off/` (39 directories), saves `filech*` (36 files, 678,258 B), `dr.ini`,
  `index\entities.json` (4,976,971 B) — **all unmodified**. This round wrote only `builder/Cache.cs`,
  `tools/cache-*-test.ps1`, `docs/RELIABILITY_SPRINT.md` and the build outputs under `gui|builder\bin\Release\`.
