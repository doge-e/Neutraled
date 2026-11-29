# The fail-closed gate for selftest evidence in verify-fast (task 12)

## 0. One-line conclusion

`tools/verify-fast.ps1` used to judge "pass" only by the subprocess **exit code**, so "the log was truncated", "a group fell below MinChecks", "there were FAILs yet it printed MAPEDIT-TEST PASS", and "it was force-run with --allow-stale" could all be misjudged as success.

A new `tools/selftest-gate.ps1` now runs one real full selftest and checks its output line by line as **evidence** (exit code / authoritative group list / per-group contract lower bound / assertion counts self-consistent / exactly one conclusion line, and it is the last one / zero FAIL / zero STALE-OVERRIDE / `GUARD ok` must appear / it must be a full run); if any item is not satisfied it returns 1.

`verify-fast` then wires that gate in as item 5 and adds a "conclusion-line assertion": if a child script exits 0 but its log has no `SELFTEST-GATE PASS` (or the identity regression has no `SELFTEST-CONTENT-IDENTITY: N/N PASS`), that item is likewise judged failed; every child script's output is logged separately, so the identity regression's conclusion is not overwritten by later steps.

Regression script `tools/selftest-gate-test.ps1`: **38/38 PASS** (47.8 s, including one real full selftest of 22.9 s).

## 1. Why the old check was not enough

Before the change, the four sub-checks in `tools/verify-fast.ps1` (105 lines) all went through:

```powershell
& powershell.exe @a
$code = $LASTEXITCODE
Report $name $code ''
```

That is: **it looked only at the exit code — no log file, no output parsing, and no full selftest at all**. Three kinds of case could fool it:

| Case | Result |
|---|---|
| The selftest log was truncated (e.g. killed halfway through writing) but the process happened to return 0 | Judged pass |
| `--allow-stale` was added by mistake (forced to run even though the source and the dll did not match) and the log contains `STALE-OVERRIDE` | Judged pass |
| A group ran only a few assertions (below MinChecks) but the conclusion line still read `MAPEDIT-TEST PASS` | Judged pass |

At the same time, although `selftest-identity-test.ps1` itself prints `SELFTEST-CONTENT-IDENTITY: N/N PASS`, that line was only **text** and `verify-fast` never looked at it —— as long as the script's exit code was 0 it counted as passed.

## 2. Baseline verification

| Item | Measured value |
|---|---|
| HEAD | `8a735ba` (task 11 content-identity commit) |
| Branch / remote | `main` / `origin/main`; 15 ahead before the change, not pushed, no tag |
| Working tree | Only `tools/verify-fast.ps1` modified (+60/−14), plus 3 new untracked files (2 scripts + 1 doc); the user's untracked files `docs/REVIEW_BUNDLE_CACHE_FP.md` and `index/entities.json` were untouched |
| Selftest groups | `--list-groups` declares **21 groups**; the `Groups` table in `MapeditSelfTest.cs` gives each group's MinChecks (755 in total when this gate was introduced; **776** now) |
| Full baseline | 955 PASS / 0 FAIL / 0 SKIP / 21 groups, about 21–23 s at the time (the baseline has since grown to **976 PASS**, about 22–28 s) |
| Old verify-fast | 4 items (5 with `-IncludePackage`), about 18 s |

## 3. Gate design (`tools/selftest-gate.ps1`, 250 lines)

### 3.1 Sources of evidence

1. `ntl-gui.exe mapedit mapedit-test --list-groups` → `groups.log` (the **authoritative group list**, not guessed from the log)
2. `ntl-gui.exe mapedit mapedit-test <data.win> <fixture> --print-contract` → `full.log` (full output, including every `PASS/FAIL` and `CONTRACT` line)
3. The exit codes of the two runs are recorded separately

`data.win` is opened read-only; the fixture directory is created under `%TEMP%` at `LogDir\fixture` and nothing is written into the repository.

### 3.2 The eight checks

| # | Check | Condition that returns 1 |
|---|---|---|
| 1 | Exit code | Selftest exit ≠ 0 |
| 2 | Basic log integrity | Log missing/empty/number of lines < groups×2+1 (suspected truncation) |
| 3 | Final conclusion line | Exactly one `MAPEDIT-TEST PASS` and it is the last `MAPEDIT-TEST` line; any `MAPEDIT-TEST FAIL` fails immediately |
| 4 | Contract lines | Each declared group has exactly one `CONTRACT group=<id> checks=<n> min=<m>` plus one `CONTRACT-ACTUAL <id>=<n>`; duplicates, undeclared groups, and unparsable lines all fail |
| 5 | Per-group compliance | `checks >= min`, and `checks == CONTRACT-ACTUAL` |
| 6 | Assertion statistics self-consistent | Number of `^PASS ` lines == sum of each group's checks; number of `^FAIL ` lines is 0 |
| 7 | Override marker and guard | `STALE-OVERRIDE` must occur 0 times; `GUARD problem` must occur 0 times; `GUARD ok` must appear (proof that the assembly identity check really ran before the run) |
| 8 | Must be a full run | No `[filter]` line may appear |

### 3.3 Output and exit codes

```text
SELFTEST-GATE groups=21 checks=976 (sum of group minimums 776) PASS lines=976 FAIL lines=0
  group=file-safety        checks=36 min=28
  … (21 lines)
SELFTEST-GATE log=<full.log path>
SELFTEST-GATE PASS
```

On failure the tail is:

```text
SELFTEST-GATE FAIL (N evidence problems)
  - <per-item diagnosis>
```

Exit codes: `0` evidence complete and passing; `1` evidence missing/incomplete or a failure present; `2` environment not satisfied (missing exe or data.win).

### 3.4 Why the pass count is not hard-coded

Integrity is judged by **group-contract self-consistency**:

- the group list comes from `--list-groups` (authoritative), not from the groups that happen to appear in the log;
- each group's lower bound comes from `MinChecks` in `MapeditSelfTest.Groups` (a compile-time contract);
- the total assertion count is obtained by summing each group's checks, then cross-checked against the number of `^PASS ` lines.

So adding or removing normal assertions only requires updating the `MinChecks` in `Groups` in step; the gate adapts automatically and the script needs no change.

`-MinTotal` is an **optional backstop** (default 0 = off): enable it only once you are sure you want to hold some total that has been reached, and follow **increase only, never decrease** —— raise it in step when assertions are added, and never lower it in order to "make the gate pass".

### 3.5 Replay mode (for regression tests)

The production path must really run once; `-ReplayLog <full.log> -ReplayGroups <groups.log> -ReplayExit <n>` only parses existing evidence, and is used in isolation by the regression tests to construct the various failure scenarios (it does not run the selftest process).

## 4. verify-fast wiring

### 4.1 Five items + logs + conclusion-line assertion

| # | Check | Conclusion-line requirement |
|---|---|---|
| 1 | `tools\*.ps1` syntax check | — |
| 2 | Cached asset root fingerprint regression | — |
| 3 | Cached build fingerprint regression | — |
| 4 | Selftest assembly identity regression | `SELFTEST-CONTENT-IDENTITY: N/N PASS` (the regex requires the numerator to equal the denominator) |
| 5 | **Selftest evidence gate (new in this task)** | `SELFTEST-GATE PASS` |
| 6 | Release directory swap rollback protection (`-IncludePackage` only) | — |

`$total` changed from 4 to **5** (6 with `-IncludePackage`).

`Invoke-ChildScript` gains two parameters:

- `-logName`: tee the child script's stdout+stderr with `Tee-Object` into `$LogDir\NN-*.log` while still printing to the console as usual;
- `-require`: an array of regexes that must all match the log text, otherwise the item is judged failed (**even when the subprocess exits 0**), with the diagnosis written as `child script exit=0 but evidence insufficient: missing conclusion line matching /…/`.

Log file names carry the step number (`02-cache-asset-root.log` … `06-package-swap-rollback.log`), so they do not overwrite each other.

### 4.2 The identity regression is not overwritten by later steps

Previously the four items shared one process output (which was not even written to disk), so the identity regression's "9/9 PASS" conclusion could only be carried indirectly by the exit code. Now it has its own file `04-selftest-identity.log` while `05-selftest-gate.log` is another file; `verify-fast` prints the log directory at the end, so each step's conclusion line can be re-checked afterwards.

## 5. Regression tests (`tools/selftest-gate-test.ps1`, 38 items)

### 5.1 Scenario list

| Group | Scenario | Expectation |
|---|---|---|
| A | Real full run: gate exit 0 + `SELFTEST-GATE PASS` + summary parsable + groups ≥ 21 + assertions ≥ sum of lower bounds + PASS lines == assertion count + 0 FAIL + no STALE-OVERRIDE + protection boundary unchanged + log written (11 items) | All PASS |
| B | replay: baseline replay | exit 0 |
| B | Selftest exit=1 / exit=3 (identity rejected) | exit 1 |
| B | Contains `STALE-OVERRIDE` (also checks that the diagnosis names it) | exit 1 |
| B | Truncate the last 3 lines (final PASS missing) | exit 1 |
| B | Delete one group's `CONTRACT` line (also checks that the diagnosis names that group) | exit 1 |
| B | One group `checks=10 < min=76` (also checks that the diagnosis names that group) | exit 1 |
| B | Turn one real `PASS ` line into `FAIL ` (also checks that the diagnosis names the FAIL) | exit 1 |
| B | Duplicate `CONTRACT` line | exit 1 |
| B | `groups.log` declares one extra group (also checks that the diagnosis names that group) | exit 1 |
| B | Log missing / empty / garbage bytes + forged PASS | exit 1 |
| B | **No false positives**: LF line endings + `/` path separator + legitimate extra diagnostic lines (`note:`/`SOURCE`/`MTIME`/`FIXTURE`) | exit 0 |
| B | `-MinTotal 9999` / `-MinTotal 900` | exit 1 / exit 0 |
| C | verify-fast stub: all green → 5/5 PASS; gate exit 0 but conclusion line FAIL → overall failure; identity 8/9 PASS → overall failure; gate exit 1 → that item FAIL; the identity and gate logs are each independently re-checkable | — |

### 5.2 Measured results

```text
===== Selftest evidence gate regression (working dir %TEMP%\ntl-selftest-gate-test-<pid>) =====
--- A. Real full run: the gate must PASS, protection boundary unchanged ---
  Real full run took 22.9 s, exit=0
--- B. replay scenarios: the gate must be fail-closed ---
--- C. verify-fast wiring: an insufficient conclusion line must fail the whole run ---
SELFTEST-GATE-TEST: 38/38 PASS
```

One run takes about **48 s** (1 real full selftest + 20 replays + 6 verify-fast stubs).
The protection-boundary snapshot (group A) covers the `file*` saves and `*.ini` under `%LOCALAPPDATA%\DELTARUNE`, `bin\ntl-gui.exe`, `index\entities.json`, `Mods`, `mods.off`, and `release` —— compared item by item before and after the run, all identical.

## 6. Verification results (measured in this task)

Evidence directory (task 12): `C:\Users\doge_e\Desktop\aiwork\out\Neutraled2\verify-gate\final`

> The numbers below are the task 12 measurements, kept as history. The selftest baseline has since grown from 955 to **976 PASS** and the sum of group minimums from 755 to **776**; the group count, the gate behaviour and the timings are unchanged.

| Item | Command | Result |
|---|---|---|
| mapedit Release build | `dotnet build mapedit\src\ntl-mapedit\ntl-mapedit.csproj -c Release` | **exit=0**, 0 errors (the 32 warnings are pre-existing), 11.0 s |
| gui Release build | `dotnet build gui\Neutraled.Gui.csproj -c Release` | **exit=0**, 0 errors (the 82 warnings are pre-existing), 9.32 s |
| Full selftest | `ntl-gui.exe mapedit mapedit-test <ch1 data.win> <fixture> --print-contract` | **955 PASS / 0 FAIL / 0 SKIP / 21 groups**, last line `MAPEDIT-TEST PASS`, 21.9 s |
| ui-feedback group | `--filter ui-feedback` | **96 PASS / 0 FAIL** |
| roomrefs group | `--filter roomrefs` | **133 PASS / 0 FAIL** |
| Identity regression | `tools\selftest-identity-test.ps1` (Windows PowerShell 5.1) | **9/9 PASS** (2 other items SKIP: missing `-OldAssembly` / `-NoContentAssembly` samples) |
| Gate run alone | `tools\selftest-gate.ps1` | **exit=0**, 21 groups / 955 assertions / lower bounds totalling 755 / 955 PASS lines / 0 FAIL lines, 21.9 s |
| Gate regression | `tools\selftest-gate-test.ps1` | **38/38 PASS**, 47.8 s |
| Fast verification | `tools\verify-fast.ps1` | **5/5 PASS**, exit=0, **38.5 s**, log directory `…\final\vf-final` |
| **pwsh 7 dual host** | `pwsh -File tools\selftest-identity-test.ps1` | **Not verified** —— this machine has no `pwsh` (absent from PATH, `C:\Program Files\PowerShell\7`, and `WindowsApps`; only Windows PowerShell 5.1.26100.9818). The pwsh 7 half of task 12's "pwsh 7 + 5.1 dual host" cannot be verified in this environment. |

`verify-fast` final-state output, current wording (the task 12 run printed the same shape with 955 assertions; the summary line and the last three lines have been reworded since):

```text
SELFTEST-GATE groups=21 checks=976 (sum of group minimums 776) PASS lines=976 FAIL lines=0
  group=file-safety        checks=36 min=28
  …
  group=identity           checks=34 min=27
SELFTEST-GATE PASS
verify-fast exit=0 elapsed_s=38.5
[PASS] selftest evidence gate  exit=0  log=…\final\vf-final\05-selftest-gate.log
result: 5/5 PASS
log dir: …\final\vf-final
(no deploy, no game launch, bin/ and release output untouched)
```

## 7. Unresolved risks

1. **The gate depends on the selftest output format**: `CONTRACT` / `CONTRACT-ACTUAL` / `MAPEDIT-TEST PASS` are the output contract of `MapeditSelfTest.cs`. If the format changes, the gate fails with "unparsable contract line / summary line" —— this is deliberate fail-closed behaviour, so changing the format requires changing this gate and the regression script in step.
2. **Replay mode does not verify a real run**: it only proves "whether the same log is fail-closed in the gate's eyes"; the real evidence comes from that one full run in group A.
3. **`--list-groups` format**: the parsing rule is "two leading spaces + group id + two or more spaces + title", aligned with `MapeditSelfTest`'s `PadRight(18)` output; if the column width changes, parsing degrades to "0 groups parsed" and fails (it will not silently pass).
4. **Does not cover a forcibly killed process**: the gate checks "log already on disk + exit code"; if the selftest process is killed by TaskKill and the exit code is still 0 (rare on Windows), only "assertion count == PASS line count + exactly one conclusion line" catches most of those cases.
5. **Does not cover concurrency**: two `verify-fast` runs at the same time contend for the assemblies under `bin\Release` and the `%TEMP%` evidence directory; the gate separates runs with `-LogDir` but there is no mutex.
6. **pwsh 7 not verified** (see the last row of section 6).
7. **The identity regression's 2 SKIP scenarios** (old-format assembly, assembly without a content manifest) need external samples and were not verified in this environment —— this is a pre-existing limitation from task 11, not introduced by this task.

## 8. Maintenance cost and compatibility

- Two scripts added and one script changed; **no production code touched** (`mapedit/src`, `gui`, and `builder` are all unchanged; the baseline numbers at `mapedit\README.md:296` are unchanged).
- Encoding discipline: `.ps1` = CRLF + UTF-8 **BOM** (Windows PowerShell 5.1 needs the BOM to read Chinese text); `.md` = LF + UTF-8 without BOM.
- Compatibility: every syntax is 5.1-compatible; `verify-fast` runs child scripts with `powershell.exe` (consistent with existing behaviour), and the regression tests likewise run the gate with `powershell.exe`.
- Elapsed time: `verify-fast` goes from about 18 s to about **38.5 s** (the new gate includes one 21.9 s full selftest); the regression script takes about **48 s**.

## 9. Reproduction commands

```powershell
# Run the gate alone (real full selftest)
powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools\selftest-gate.ps1 -LogDir "$env:TEMP\gate-evidence"

# Only parse existing evidence (for regression)
powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools\selftest-gate.ps1 -ReplayLog <evidence>\full.log -ReplayGroups <evidence>\groups.log -ReplayExit 0

# The gate's own isolated regression (38 items, about 48 s)
powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools\selftest-gate-test.ps1 -Keep

# Complete fast verification (5 items, about 38.5 s)
powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools\verify-fast.ps1
```
