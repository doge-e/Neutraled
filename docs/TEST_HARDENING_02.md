# Task 02: hardening the cache-fingerprint regression tests + a non-destructive verification entry point

**Scope**: touches only the two existing regression-test scripts under `tools/`, and adds `tools/verify-fast.ps1`.
**Unchanged**: any source in `builder/`, `gui/`, `mapedit/`; `bin/ntl-gui.exe`; the official release directory; saves / `dr.ini` / `mods` / `mods.off` / `index`.

## 1. Summary of conclusions

| Item | Result |
|---|---|
| Rebuilt `cache-build-fp-test.ps1` | No longer touches the repository build outputs (the whole layout is copied to `%TEMP%`); S1/S2/S2b/S3 all PASS, 2.3–2.5 s |
| Hardened `cache-asset-root-test.ps1` | T1–T5 all PASS; tmp directory names include the PID; a copy failure → exit 2 with no leftovers (fault injection measured) |
| New `tools/verify-fast.ps1` | A non-destructive entry point (syntax check + the two cache regressions), 3/3 PASS, about 5 s; explicitly does not deploy or launch the game |
| Evidence that the tests are effective | Reproduces `api fingerprint = noapi` with the **pre-fix** `ntl-gui.exe` from the official package (so the T2 assertion can distinguish); the failing output of the build defect before the `6f2ddce` fix was preserved |
| Evidence of no side effects | The size+mtime of 6 build-output files are identical before and after running the tests; no new leftovers under `%TEMP%` |

## 2. Phase 1 baseline verification (measured)

- Branch `main`, HEAD `e336528` (the commit after `6f2ddce` is the `e336528` report commit); `origin/main..HEAD` = 4 unpushed commits.
- At the start of the task the workspace had `?? docs/REVIEW_BUNDLE_CACHE_FP.md` and `?? index/entities.json` (both kept, neither included in this task's commit).
- Side effects of `tools\verify-all.ps1` (which is why it cannot simply be wired in): for each chapter it modifies `mods\AutoTest\...\scr_root_auto.gml`, runs `Stop-Process DELTARUNE`, `ntl-gui.exe --deploy --chapter ...`, `Start-Process steam://rungameid/1671210`, reads `%LOCALAPPDATA%\DELTARUNE\Neutraled\dr-api.log`, and writes `_test\verify_report.txt`.
  ⇒ **the behaviour of `verify-all.ps1` is not modified**; a separate non-destructive entry point is built instead.

## 3. Phase 2 changes

### 3.1 `tools/cache-build-fp-test.ps1`: switch to a `%TEMP%` copy layout (the core change)

Side effects of the old implementation: it directly changed the mtime of `gui\bin\Release\net9.0-windows\ntl-gui.dll` / `ntl-builder.dll` **inside the repository**, restoring it via `try/finally`. If the process were killed, hit a breakpoint, or a disk write failed, the repository outputs would keep a modified mtime, which then affects later deployment-signature decisions.

New implementation:

1. First copy the whole development layout to `%TEMP%\ntl-build-fp-<yyyyMMdd-HHmmss>-<PID>\Neutraled\`:
   - `bin` ← a full copy of `gui\bin\Release\net9.0-windows\` (308 files / about 189 MB)
   - `api` ← the real `api/` (414 files / 879 KB)
   - `fonts` ← the real `fonts/` (15 files / 1.3 MB)
2. Reproduce the defect by changing only the mtime of the **temporary copy**; repository outputs are read-only.
3. `finally` restores the temporary copy's mtime as a double safeguard (even if an assertion throws); `-Keep` keeps the tmp directory for diagnosis; a cleanup failure prints a **warning** (no longer silent).
4. The assertion intent is unchanged: S1 the baseline signature is readable / S2 changing `ntl-gui.dll`'s mtime changes the fingerprint / S2b changing `ntl-builder.dll`'s mtime changes the fingerprint / S3 after restoring, it is back to the baseline.

> Why copy everything instead of a minimal assembly set: measured, copying only the 4 `ntl-*.dll` + runtimeconfig + deps fails —
> `Could not load file or assembly 'UndertaleModLib, Version=0.8.3.0' ... at Neutraled.Builder.Injector..cctor()`.
> A full copy has the highest fidelity; measured, copying + cleanup takes about 2.4 s in total, which is acceptable.

### 3.2 `tools/cache-asset-root-test.ps1`: robustness and documentation alignment

| Problem (old) | Handling (new) |
|---|---|
| `New-PublishLayout` was called outside `try`, so a copy failure threw a bare exception and left a tmp directory | Moved inside `try`; an exception → prints `[error]` + `exit 2`; `finally` handles cleanup |
| tmp name `yyyyMMdd-HHmmss` (no PID) could collide on concurrent runs within the same second | Appended `-<PID>` |
| Cleanup used `-ErrorAction SilentlyContinue`, so failures were silent | Changed to explicit capture and printing `[warning] ... please delete manually: <path>` |
| After T5's `Rename-Item api → api-away`, an assertion exception left it unrestored | A local `try/finally` guarantees the rename is rolled back |
| T4 changed the mtime of an api file without restoring it (with `-Keep` a modified copy remained) | A local `try/finally` restores it |
| The header comment only said "copies the real api/fonts", inconsistent with the actual `Cache.AssetRoot()` criterion (contains an `api` subdirectory + one of `builder`/`fonts`/`lang` at the same level) | The header comment now describes the criterion accurately and maps it item by item to the layout this script builds |
| No elapsed-time output | Added elapsed-time output |

**Implementation unchanged** (`Cache.AssetRoot()`'s criterion is itself correct; only the documentation needed aligning; this task does not change business code).

## 4. Phase 3 verification entry point

New `tools/verify-fast.ps1` (non-destructive):

1. Syntax check of `tools\*.ps1` (`Parser::ParseFile`, reporting every error)
2. `cache-asset-root-test.ps1` (T1–T5, all on `%TEMP%` copies)
3. `cache-build-fp-test.ps1` (S1/S2/S2b/S3, all on `%TEMP%` copies)
4. Optional `-IncludePackage`: `package-swap-rollback-test.ps1` (release-directory swap rollback protection; its output also stays entirely in `%TEMP%`; not run by default because it really performs one packaging, which is slow)

The script explicitly states: **it does not deploy, does not launch the game, does not overwrite `bin/ntl-gui.exe`, does not replace the official release directory, and does not modify saves/Mods/index**.
Full deployment verification still goes through `tools/verify-all.ps1` (which launches the game), with no changes made to it.

## 5. Phase 4 verification record (commands and real output)

### 5.1 Syntax check

```
powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools\verify-fast.ps1
[PASS] syntax check  exit=0  8 .ps1 files
```

### 5.2 The two cache regressions (after the rewrite)

```
===== cache build fingerprint regression test (temporary copy layout) =====
PASS  S1 the state signature of the temporary layout is readable  sig=62dca1fa3ac48b79
PASS  S2 changing ntl-gui.dll's mtime changes the signature (unchanged before the fix)  base=62dca1fa3ac48b79 touched=f8e9fc445e5376e6
PASS  S2b changing ntl-builder.dll's mtime changes the signature (unchanged before the fix)  base=62dca1fa3ac48b79 touched=cd5f1fb8eb455af7
PASS  S3 after restoring the mtime the signature is back to the baseline  restored=62dca1fa3ac48b79 base=62dca1fa3ac48b79
elapsed: 2476 ms   result: all passed   (exit 0)

===== deployment cache asset fingerprint regression test =====
PASS  T1 the dev layout's api fingerprint is valid  api=685abc4d36f9cdfc
PASS  T2 the simulated publish layout's api fingerprint is resolvable (noapi before the fix)  api=685abc4d36f9cdfc
PASS  T3 the publish layout's api fingerprint matches the dev layout  dev=685abc4d36f9cdfc pub=685abc4d36f9cdfc
PASS  T4 the fingerprint changes after modifying an api file (proving it is not a constant)  before=685abc4d36f9cdfc after=7b4c738a723fc2ea
PASS  T5 when the api directory is missing it degrades to noapi and exits normally  api=noapi
elapsed: 2360 ms   result: all passed   (exit 0)
```

`verify-fast.ps1` summary: `Result: 3/3 PASS` (exit 0), `(not deployed, game not launched, bin/ and the official release directory unmodified)`.

### 5.3 The tests really do distinguish "before the fix" (effectiveness evidence)

Running the same simulated release layout with the **pre-fix** single-file build from the official release directory:

```
old exe: 64123791 B   exit=0
Game root: C:\Users\doge_e\AppData\Local\Temp\ntl-oldprobe-...\Neutraled
api fingerprint: noapi          ← before the fix it was always noapi, exactly T2's failure condition
```

The pre-fix failing output of `S2/S2b` (`base=686d78bbf434742d touched=686d78bbf434742d`) was measured and preserved when `6f2ddce` was committed; the rewrite only changed the object under test (repository outputs → tmp copy), not the assertion definitions.

### 5.4 Side-effect verification

- `size + LastWriteTimeUtc` of 6 files under `gui\bin\Release\net9.0-windows\` (`ntl-gui.dll`/`ntl-builder.dll`/`ntl-mapedit.dll`/`ntl-studio.dll`/deps/runtimeconfig) sampled before and after running `verify-fast`: **all identical**.
- `ntl-*` directories under `%TEMP%`: **no new leftovers** after running the tests.
- Also cleaned up one historical leftover `%TEMP%\ntl-cache-fp-143726` (726 files / 190,924,826 B, left by an older version of the script at 2026-11-20T06:37:26Z) — deleted after confirming the path was under `%TEMP%`.

### 5.5 Failure-path fault injection (in-band test)

Temporarily renaming the repository's `api/` so that `New-PublishLayout`'s `Copy-Item` must fail:

```
FAIL  T1 the dev layout's api fingerprint is valid  api=noapi
[error] Cannot find path '...\Neutraled\api' because it does not exist.
exit=2 (expected 2)
tmp directory: no new leftovers ✓
api restore check: True  file count=414
dev fingerprint after restore: api fingerprint = 685abc4d36f9cdfc, state signature = 4d3287733839446a
```

### 5.6 Protected baseline (identical before and after the task)

| Object | Measured |
|---|---|
| `bin\ntl-gui.exe` | 64,185,267 B, mtime 2026-11-19T14:05:20.4175129Z, first 16 chars of SHA256 = `2CFC206B17B7786D` |
| Official release directory `release\Neutraled-1.2.1` | 1021 files / 92,629,435 B |
| `index\entities.json` | 4,976,971 B (not committed, not modified) |
| Saves `filech*` | 36 files / 678,258 B |
| `mods` / `mods.off` | 1 / 39 subdirectories |

## 6. Uncovered risks and known limitations

1. **Cost**: each `cache-build-fp-test` copies about 190 MB into `%TEMP%` (about 1 s on this machine; potentially slower on an HDD or with antivirus). Use `-Keep` to keep the tmp directory for diagnosis; a normal exit deletes it automatically.
2. **Dependency on textual output**: both scripts read values from `--cache-check`'s label text (`state signature`, `api fingerprint`). If those labels change, the tests FAIL (rather than silently passing), which is the safe direction, but the regexes must be updated in step.
3. **Coupling to the fingerprint definition**: S2/S2b/T4 assume "the current fingerprint = size+mtime". If the fingerprint is later changed to a content hash (N2/M2 in `docs/AUDIT_01.md`), these three assertions will break or need rewriting — this is a deliberate guard rail: changing the definition must change the tests too.
4. **What was not really fault-injected**: a full disk, a target directory without write permission, and a `Remove-Item` failure during cleanup. The code paths are implemented with `try/catch/finally` + warnings, but only one injection was performed ("source directory missing" via renaming `api/`).
5. **The syntax check in `verify-fast.ps1`** parses with the current host parser (pwsh 7), while CI/actual runs mostly use `powershell.exe` 5.1; the scripts are all written in 5.1-compatible syntax, but any parsing difference between the two would not be caught by this entry point.
6. **`-IncludePackage` was not run this time**: `package-swap-rollback-test.ps1` really runs `package.ps1` once (several minutes); this task did not run it, leaving it for manual execution when needed.
7. **No CI integration**: the repository has no CI configuration, so this entry point only solves "one-click local/manual runs" and is not wired into an automated pipeline.

## 7. How to roll back

```
git checkout -- tools/cache-asset-root-test.ps1 tools/cache-build-fp-test.ps1
Remove-Item tools/verify-fast.ps1
```

Or `git revert <this task's commit>`. The rewrite of the two test scripts does not change assertion numbers or semantics; after rolling back, the old scripts still run (returning to the old behaviour of "directly changing repository output mtimes").

## 8. Final workspace state

```
 M tools/cache-asset-root-test.ps1      (+127/− lines, rewritten as a robust version)
 M tools/cache-build-fp-test.ps1        (rewritten to a %TEMP% copy layout)
?? tools/verify-fast.ps1                (new, non-destructive entry point)
?? docs/TEST_HARDENING_02.md            (this report)
?? docs/REVIEW_BUNDLE_CACHE_FP.md       (pre-existing before the task, not part of this task's commit)
?? index/entities.json                  (pre-existing, user index, read-only)
```

This task's commit contains only the first four entries; nothing was pushed, no tag was created, and the release artifact and user data were not modified.
