# Task 03 verification report: rollback protection when release directory replacement fails

- Date: 2026-11-19
- Subject: `tools/package.ps1` (release packager)
- Conclusion: **Fixed and verified (28/28 assertions PASS). When the swap fails, the original official directory is restored automatically and checked for consistency; when the restore also fails, all recoverable content is kept and the three paths and their states are reported explicitly. The changes are limited to `tools/package.ps1` + a new test script + this report; `bin\ntl-gui.exe` was not overwritten, the official release directory was not replaced, no tag was created, and nothing was pushed.**

## 1. Start and end state

| Item | Value |
| --- | --- |
| Branch | `main` |
| Task 02 commit (start point) | `237a9f4` fix(tools): release script reads the project version + atomic staging publish, a failure does not damage old artifacts (task 02) |
| Changes in this task | `M tools/package.ps1`, `?? tools/package-swap-rollback-test.ps1`, `?? docs/RELEASE_VERIFY_03.md` |
| Pre-existing untracked files not included in the commit | `?? index/entities.json` (pre-existing before the task, kept untracked) |

## 2. The defect before the fix

The swap section (lines 197–206 of the 226-line version before the change) was:

```powershell
if (Test-Path -LiteralPath $rel) {
    $backup = $rel + '.bak-' + $stamp
    Move-Item -LiteralPath $rel -Destination $backup
    Write-Host ('  [swap] previous artifact kept as: ' + $backup)
}
Move-Item -LiteralPath $stage -Destination $rel
$ok = $true
```

Failure path: after the first `Move-Item` succeeds (the official directory is now `.bak-<stamp>`), the second `Move-Item` (staging → official directory) fails ⇒ catch only calls `Fail` to print and then `exit 1`, and `finally` deletes staging because of `-not $ok` ⇒ **the official directory is gone, and the backup sits in place with nobody restoring it**.

## 3. Change list (`tools/package.ps1`, 226 → 284 lines, UTF-8 BOM kept)

1. New parameter: `[ValidateSet('none','swap','restore')][string]$FailAt = 'none'` (test injection only; official releases keep `none`).
2. New helper `Get-DirFingerprint([string]$path)`: returns `Files` (recursive file count) and `ExeLen` (byte size of `install\ntl-gui.exe`), used for the consistency check after a restore.
3. Added `$protectStage = $false`; `finally` now keeps staging only under `if ($KeepStage -or $protectStage)` — when the restore fails, staging must be left behind as material for manual recovery.
4. **The swap section was rewritten as a whole**:
   - On a backup-name conflict, append an 8-character guid suffix (a re-run within the same second will not stuff the old directory into an existing backup directory).
   - "Already moved" is decided from the actual filesystem state: `$relMoved = -not (Test-Path -LiteralPath $rel)`, without relying on the exception type.
   - When moving staging in fails:
     - if the official directory is still in place → fail immediately without touching anything;
     - if it has been moved → move the backup back immediately and compare it with the pre-swap fingerprint via `Get-DirFingerprint` (file count + installer byte size); only a match declares "restored";
     - if the restore action itself fails (or the post-restore check does not match) → set `$protectStage = $true`, and in the failure message give the three absolute paths and their individual states (official directory: absent / present but not overwritten; backup: present or not; staging: kept), plus both failure reasons.
   - Only the success path runs the existing "keep only the most recent `.bak-*`" cleanup; the failure path deletes no backups.

## 4. Swap/restore state machine

| Scenario | Official directory | Backup | staging | Exit code | Report |
| --- | --- | --- | --- | --- | --- |
| Normal | New artifact | `.bak-*` (1 kept) | Deleted | 0 | Existing output of the success path |
| Build-stage failure (`-NoPublish`) | Untouched in place (not moved) | Not created | Deleted | 1 | Failure reason |
| Staging move-in fails, restore succeeds | Backup moved back, fingerprint matches the pre-swap state | Moved back (no residue) | Deleted | 1 | "swap failed, original official directory restored (file count and installer size check match)" + reason |
| Staging move-in fails, restore also fails | Absent (or not overwritten) | Kept, fingerprint intact | Kept | 1 | "automatic restore failed, manual handling required (nothing was deleted)" + the three paths and their states + both reasons |

## 5. Test script and evidence

### 5.1 Script

Added `tools/package-swap-rollback-test.ps1` (165 lines, BOM, 0 syntax errors). All output is written to the directory given by `-Work`; the repository, `bin\`, and the official release directory are not touched.

```
powershell -NoProfile -ExecutionPolicy Bypass -File tools\package-swap-rollback-test.ps1 [-Base <existing Neutraled-1.2.1 directory>] [-Work <work root>]
```

If `-Base` is not passed, a normal package run is performed inside the work root first, as the baseline.

### 5.2 The four cases

- **A normal packaging**: exit code 0; the old artifact becomes the backup; the new artifact is in place; no staging residue.
- **B build-stage failure (`-NoPublish`)**: exit code 1; the official directory's file count, total bytes, installer SHA-256, and directory mtime are all unchanged; no backup is created; no staging residue.
- **C simulated staging move-in failure (`-FailAt swap`)**: exit code 1; the message states that the restore succeeded; the official directory exists and its file count/total bytes/SHA-256/mtime match the pre-swap values; the backup has been moved back (no `.bak-*` residue); staging has been cleaned up.
- **D simulated restore failure as well (`-FailAt restore`)**: exit code 1; the message states that the automatic restore failed and includes the three paths; the official directory does not exist; 1 `.bak-*` is kept and its content fingerprint equals the pre-swap one; 1 `.staging-*` is kept.

### 5.3 Actual run log (three runs, all really executed)

| Run | Work root | Exit code | Assertions | Elapsed | Notes |
| --- | --- | --- | --- | --- | --- |
| 1 | `Desktop\aiwork\out\Neutraled2\rollback-03` | 1 | The script aborted itself midway | 321.2 s | Defect in the test script itself: under `$ErrorActionPreference='Stop'` the stderr of a child process exiting 1 became `NativeCommandError`, terminating the assertion flow → locally changed to `Continue` inside `Pkg` |
| 2 | `…\rollback-03b` | 1 | 23/28 PASS, 5 FAIL | 55.4 s | `-FailAt restore` on its own does not trigger a swap failure first, so case D actually ran as a normal package run ⇒ the injection condition was changed so that both `swap` and `restore` first cause a swap failure |
| 3 | `…\rollback-03c` | **0** | **28/28 PASS, 0 FAIL** | **54.2 s** | Passed |

Run 3 command and the exact values:

```
powershell -NoProfile -ExecutionPolicy Bypass -File tools\package-swap-rollback-test.ps1 ^
  -Base C:\Users\doge_e\Desktop\aiwork\out\Neutraled2\candidate-02\release\Neutraled-1.2.1 ^
  -Work C:\Users\doge_e\Desktop\aiwork\out\Neutraled2\rollback-03c
```

- Baseline: `files=1025 bytes=92,306,778 exe=64,185,262 sha=FD3F08DF6E554895…`
- A: exit 0, `files=1027`, `bak=1`, `staging=0`
- B: exit 1, `1025 -> 1025`, `92,306,778 -> 92,306,778`, SHA unchanged, mtime unchanged (23:09:00), `bak=0`, `staging=0`
- C: exit 1, message `[package] swap failed, original official directory restored (file count and installer size check match): …\rollback-03c\C\r…`; file count/total bytes/SHA/mtime (23:09:02) all match; `bak=0`, `staging=0`
- D: exit 1, the official directory does not exist, `bak=1` (fingerprint = pre-swap), `staging=1`, the message contains the three paths

## 6. Evidence of untouched state

| Object | State |
| --- | --- |
| `bin\ntl-gui.exe` | 64,185,267 B / 2026-11-19 22:05:20 / SHA-256 `2CFC206B17B7786D…` (timestamp predates this task, not modified) |
| Official release directory `…\Neutraled2\release\Neutraled-1.2.1` | 1021 files / 92,629,435 B / exe 64,123,791 B / SHA-256 `A6C94F73A20D765C…` / mtime 2026-11-18 17:50:34 (consistent with the task 02 report) |
| `mods/`, `mods.off/`, saves, `index/` | Unchanged |
| tag / remote | Not created, not pushed |

## 7. Known limitations

1. `-FailAt` is a **fault-injection switch**, existing only to verify that the rollback path works; keep the default `none` for official releases.
2. The consistency check after a successful restore is "recursive file count + installer byte size", not a full per-file SHA-256 comparison (a full comparison of 1025 files would noticeably lengthen the test, and the directory is moved back by a single rename, so its content cannot change).
3. The timestamp check relies on the fact that "the directory is moved back by a single rename"; if restore ever becomes copy-based, the assertions must be adjusted accordingly.
4. publish cold start is slow (about 5 minutes for phase A of run 1, 8.3 s after warm-up); the total test time depends on the build cache state.
5. The test runs only inside a single `-Work` directory and does not verify rollback on the real release directory (per the task requirement, the official directory was not replaced).

## 8. Next steps awaiting approval (not executed on my own)

1. Overwrite `bin\ntl-gui.exe` (smallest, reversible).
2. Replace the official release directory `release\Neutraled-1.2.1` with the candidate package (handle the example-mod difference first).
3. Create a tag / push to the remote.
