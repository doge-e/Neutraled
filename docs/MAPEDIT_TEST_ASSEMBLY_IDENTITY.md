# MER self-test assembly identity verification (task 10)

Date: 2026-11-20  baseline commit: `12669bb` (`main`, `origin/main` ahead 13)  environment: Windows + .NET 9 (`C:\Users\doge_e\.dotnet`)

## 0. One-line conclusion

`ntl-gui.exe mapedit mapedit-test` actually loads `gui\bin\Release\net9.0-windows\ntl-mapedit.dll`, not the source tree itself.
Building only `ntl-mapedit.csproj` does not update that copy in the GUI directory, so "not a single newly written assertion ran" and "MAPEDIT-TEST PASS" can both be true at the same time.
Task 10 added a **non-bypassable gatekeeper** on the GUI side (coverage + path), and **identity and freshness diagnostics + a contract lower bound** on the mapedit side: when the loaded DLL has no self-test identity, its path differs from the expected one, or the source is newer than the DLL, the run is **refused with exit code 3** and never prints PASS.

## 1. Problem: silently loading an old DLL produces a false PASS

Task 09 situation: `gui\bin\Release\net9.0-windows\ntl-mapedit.dll` was an old build from 17:27,
while the 15 new `dpiplace:` assertions added to `MapeditSelfTest.cs` existed only in the newer source. Running `--filter ui-feedback` still printed `MAPEDIT-TEST PASS` and returned 0.

Reproduction evidence (measured this round, 2026-11-20):

1. Unpacked the previous commit `127d9b9` with `git archive --format=tar`, set `$env:NTL_UTMT_DIR='<game root>\UTMT'`, and built to get the **old** `ntl-mapedit.dll` (1,489,920 B, `FileVersion 1.2.1.0`, `ProductVersion 1.2.1` without a commit suffix).
2. Copied the whole `gui\bin\Release\net9.0-windows` directory to an isolated harness and overwrote its `ntl-mapedit.dll` with the old DLL.
3. Ran `ntl-gui.exe mapedit mapedit-test <game root>\chapter1_windows\data.win <temp work> --filter ui-feedback`:
   **`exit=0`, `PASS=81`, `FAIL=0`, `dpiplace:` appeared 0 times, `MAPEDIT-TEST PASS` at the end**.
   The same command with the new DLL (1,508,352 B) gives **96 PASS** (including 15 `dpiplace:`). The old DLL silently swallowed every new assertion from task 09.

Two pseudo-criteria that were ruled out:

- "A DLL newer than the exe is suspicious" — the apphost `ntl-gui.exe` is written only on the first build and is not updated afterwards, so a DLL newer than it is normal in an incremental build.
- "The commit in `ProductVersion` must equal HEAD" — all three DLLs this round said `1.2.1+127d9b9…` while HEAD was already `12669bb`; the build happened before the commit and its content is actually new, so using it as a rejection condition would misfire reliably.

## 2. Baseline verification (before the change)

- Repository: `C:\Program Files (x86)\Steam\steamapps\common\DELTARUNE\Neutraled`; branch `main` @ `12669bb`; `origin/main..HEAD` = 13, `HEAD..origin/main` = 0; remote `git@github.com:doge-e/Neutraled.git`.
- The working tree had only two **user-untracked files**: `docs/REVIEW_BUNDLE_CACHE_FP.md`, `index/entities.json` — read-only throughout this round, unmodified, uncommitted.
- Self-test entry point: the `mapedit-test` branch of `mapedit/src/ntl-mapedit/Program.cs` (`--list-groups` / `--filter` / `--print-contract` / `--allow-stale` / `--expect-assembly`), which finally forwards to `MapeditSelfTest.Run(src, workDir, filter)`.
- Group table: `MapeditSelfTest.Groups` (20 groups, `GroupSpec(Id, Title, MinChecks)`), printed by `ListGroups()`; at the end a uniform `MAPEDIT-TEST PASS` / `MAPEDIT-TEST FAIL (n)` + `return fails == 0 ? 0 : 1`.
- Build chain: `gui/Neutraled.Gui.csproj` copies the `ntl-mapedit` output into `gui\bin\...` via `ProjectReference` — **building only the mapedit project does not update the copy in the GUI directory**, which is the root of the problem.
- `tools/verify-fast.ps1` originally ran only 3 items (script syntax, cached asset root fingerprint, cached build fingerprint) and **did not run the mapedit self-test**.

## 3. Mechanism design

### 3.1 The gatekeeper must live on the GUI side

Any protection code inside `mapedit` comes from the DLL that gets loaded. If the gatekeeper were written in `MapeditSelfTest`, the old code in the old DLL would not even know the new switch and would still silently PASS.
So `gui/SelfTestGuard.cs` (97 lines) was added, executed in `gui/Program.cs` **before** `mapedit-test` is forwarded to `NtlMapEdit.Program.Main`:

```csharp
if (rest.Length > 0 && rest[0].Equals('mapedit-test', StringComparison.OrdinalIgnoreCase))
{
    int guard = SelfTestGuard.Ensure(rest);
    if (guard != 0) return guard;
}
```

`SelfTestGuard.Ensure` does two things that require no trust in the logic of the DLL under test:

1. **Coverage**: `typeof(NtlMapEdit.Program).Assembly.GetType('NtlMapEdit.SelfTestIdentity', false) == null` → this is an old build or a replaced copy; refuse.
2. **Path**: `asm.Location` must equal `Path.Combine(AppContext.BaseDirectory, 'ntl-mapedit.dll')` (OrdinalIgnoreCase) → prevents "the new one is in the expected directory but something else was actually loaded".

On refusal it prints `GUARD problem: …` + `MAPEDIT-TEST FAIL: refusing to run the self-test (the loaded ntl-mapedit.dll does not match the current source)` + a fix, returns `3`, and **never** prints `MAPEDIT-TEST PASS`.

### 3.2 Identity and freshness on the mapedit side (`mapedit/src/ntl-mapedit/SelfTestIdentity.cs`, 203 lines)

- `DescribeAssembly()`: path, byte count, SHA256, mtime, FileVersion, ProductVersion, printed as a single `ASSEMBLY …` line (fixed field order, for script parsing). **The path is the only authority; time and size are diagnostics only**.
- `FindSourceRoot(startDir)`: walks up at most 8 levels from the start directory looking for a directory that contains `mapedit/src/ntl-mapedit/MapeditSelfTest.cs`; returns `null` when not found (must be distinguished from "stale").
- `NewestSource(repoRoot)`: scans `*.cs` / `*.csproj` under that directory (excluding `bin/`, `obj/`), takes the newest mtime, prints `SOURCE root=… files=… newest=…@…`.
- `Evaluate(…)`: four states — `Fresh` (source not newer than the assembly), `Stale` (source newer, must refuse), `NoSourceTree` (no source tree found, degrade), `NoAssemblyFile` (single-file publish / in-memory load, degrade); the 2 s tolerance only absorbs file system time granularity.
- `MatchesExpectation(actual, expect)`: **full-name comparison** of the expected artifact path passed via `--expect-assembly` against the actually loaded path (no time comparison).

`CheckAssemblyIdentity` runs at the start of `Run`, prints the three lines `ASSEMBLY` / `SOURCE` / `IDENTITY freshness=…`, and then:

| Condition | Behaviour | Exit code |
| --- | --- | --- |
| `--expect-assembly` does not match the actual path | prints `MAPEDIT-TEST FAIL: --expect-assembly mismatch…` | 3 |
| `freshness=stale` without `--allow-stale` | prints `MAPEDIT-TEST FAIL: the loaded ntl-mapedit.dll is older than the source, refusing to run (otherwise it would print a false PASS)` + a fix | 3 |
| `freshness=stale` with `--allow-stale` | prints `STALE-OVERRIDE forced with --allow-stale: the result may lack new assertions from the source and cannot be used as passing evidence.` | continue (0/1) |
| `fresh` / `no-source-tree` / `no-assembly-file` | continue | 0/1 |

Exit code semantics are unified as: **0 all passed / 1 assertion failures / 2 argument or environment error / 3 identity or freshness not satisfied (run refused)**.

### 3.3 Contract lower bound (preventing "zero findings also counts as passing")

Every group in the `Groups` table gains `MinChecks`, set to about 80% of the measured assertion count (file-safety 28 / doc-roundtrip 16 / live-save 9 / mod-startup 12 / canvas-target 27 / backup-rotate 13 / clone-instance 12 / backup-save 4 / keymap-transform 68 / tiles-place 51 / autotile 35 / layers 42 / pipette 11 / editor-files 36 / selection-learn 20 / ui-feedback 76 / roomrefs 106 / shortcuts 33 / catalog-static 109 / codews 20 / identity 14).
When the number actually executed in a group falls below the lower bound, it is **recorded as FAIL and stated explicitly** rather than passing silently; `--print-contract` outputs `CONTRACT-ACTUAL <group>=<measured>` and `CONTRACT group=… checks=… min=…`, which makes backfilling easy after adding or removing tests.
Measured (this round): `ui-feedback=96`, `roomrefs=133`, `identity=18`, full run **939 PASS / 0 FAIL**.

### 3.4 Key decisions and rationale

- **Gatekeeper on the GUI side**: as stated above, the code inside mapedit is the object under test and cannot be trusted.
- **No timestamp or commit as the sole rejection criterion**: incremental builds (DLL newer than the apphost) and pre-commit builds (ProductVersion behind HEAD) both misfire; instead "coverage + path" must pass, and time is used only for the `stale` diagnostic.
- **The source tree is searched upward only from `AppContext.BaseDirectory`**: the regression script initially used `Environment.CurrentDirectory` as a fallback, but in the isolated harness the current directory still pointed at the real repository, so "run outside the repository / from a publish directory" was misjudged as `stale` (2 FAILs measured). After removing the fallback, `no-source-tree` really means "this DLL is not inside a source tree".
- **A refusal must pinpoint the problem**: the failure output gives the actually loaded path, byte count, SHA256, the newest source file with the time difference, and a fix command that can be run directly.

## 4. Actual changes (measured with `git diff --numstat`)

| File | Change | Description |
| --- | --- | --- |
| `gui/Program.cs` | +7 / −0 | gatekeeper in front of the mapedit-test branch |
| `gui/SelfTestGuard.cs` | new file, 97 lines | coverage + path checks, `ExitRefused = 3` |
| `mapedit/src/ntl-mapedit/SelfTestIdentity.cs` | new file, 203 lines | identity, source tree, freshness, expected-path comparison |
| `mapedit/src/ntl-mapedit/MapeditSelfTest.cs` | +189 / −23 | three identity output lines + refusal policy + contract lower bound + 18 assertions in the identity group |
| `mapedit/src/ntl-mapedit/Program.cs` | +23 / −3 | parsing and usage text for `--print-contract` / `--allow-stale` / `--expect-assembly` |
| `tools/selftest-identity-test.ps1` | new file, 148 lines | 6-scenario regression (isolated copy) |
| `tools/verify-fast.ps1` | +4 / −2 | new 4th item "self-test assembly identity regression", a 5th item with `-IncludePackage` |

Line endings and encoding: `.cs` is always LF + UTF-8 without BOM, `.ps1` keeps the repository's existing CRLF + UTF-8 BOM, `.md` is LF.

## 5. Verification results (all measured)

| Scenario | Command summary | Exit code | Key output | Log |
| --- | --- | --- | --- | --- |
| Normal, inside the repository | `--filter identity` | 0 | `GUARD ok`, `freshness=fresh`, `MAPEDIT-TEST PASS` | `run1-identity.log` |
| **Old DLL (task 09 situation)** | isolated harness + 1,489,920 B old DLL, `--filter ui-feedback` | **3** | `GUARD problem: the loaded ntl-mapedit.dll has no NtlMapEdit.SelfTestIdentity…`, **no PASS** | `harness-old-dll.log` |
| New DLL outside the repository | isolated harness, no source tree | 0 | `SOURCE root=none`, `freshness=no-source-tree`, PASS | `harness-new-dll.log` |
| Source newer than the DLL | source mtime inside the harness set to DLL + 5 min | **3** | `IDENTITY freshness=stale … source newer by 300 s` + run refused | `harness-stale.log` |
| `--allow-stale` | same, with the switch added | 0 | `STALE-OVERRIDE … cannot be used as passing evidence` | `harness-stale-override.log` |
| `--expect-assembly` mismatch | points at a non-existent path | **3** | `--expect-assembly mismatch` | `expect-wrong.log` |
| `--filter ui-feedback` | inside the repository | 0 | 96 PASS, 15 `dpiplace:` | `filter-ui-feedback.log` |
| `--filter roomrefs` | inside the repository | 0 | 133 PASS, 0 `dpiplace:` | `filter-roomrefs.log` |
| Full run | `--print-contract` | 0 | **939 PASS / 0 FAIL**, `CONTRACT-ACTUAL identity=18` | `full3-with-contract.log` |
| Regression script | `tools\selftest-identity-test.ps1` | 0 | **6/6 PASS** (including `-OldAssembly`) | `%TEMP%\ntl-selftest-identity-*` |
| `verify-fast` | 4 items | 0 | **4/4 PASS**, total **10.7 s** | `verify-fast-after.log` |

Build time (Release, warm `obj`): `ntl-mapedit.csproj` 2.7–3.2 s, `Neutraled.Gui.csproj` 1.4–1.7 s, both 0 errors.
Self-test overhead: each run does one extra SHA256 (about 1.5 MB, milliseconds) and one source-tree scan (95 files); `--filter identity` still takes seconds.

### 5.1 Regression script `tools/selftest-identity-test.ps1`

All 6 scenarios run on an **isolated copy** under `%TEMP%\ntl-selftest-identity-<pid>`; they do not touch the repository build artifacts, do not modify real timestamps, and do not rename repository directories:

1. Normal pass inside the repository (fresh + PASS)
2. Harness fakes "source newer than the DLL" → 3 and no PASS
3. Same harness plus `--allow-stale` → 0 + `STALE-OVERRIDE`
4. Delete the source tree in the harness → 0 + `no-source-tree` (no false alarm for a publish build or a run outside the repository)
5. `--expect-assembly` points at a non-existent path → 3
6. `-OldAssembly` names an old assembly → 3 + `GUARD problem` (prints `[SKIP]` when it is not supplied)

Measured: passes in both `pwsh` and **Windows PowerShell 5.1**; when wired into `verify-fast` it does not pass `-OldAssembly` by default, so verify-fast shows 5 PASS + 1 SKIP and still judges the run as passing.

## 6. Maintenance cost and compatibility

- **`MinChecks` must be backfilled after adding or removing assertions**: run `--print-contract` once to get `CONTRACT-ACTUAL`, then update that group's number to about 80% of it; this is the only maintenance point that needs manual follow-up.
- **Publish package and running outside the repository**: no source tree found → `no-source-tree` degrades to a pass (no false alarm), while the coverage and path checks still apply.
- **Single-file publish and in-memory load**: `asm.Location` may be empty → `NoAssemblyFile`, which relies on the coverage check only and makes no freshness judgement.
- **Zero impact on normal builds and MER runs**: the gatekeeper runs only on the `mapedit-test` subcommand path; the GUI and editor startup paths are unchanged line for line.
- **Machine-parseable by CI and scripts**: `GUARD …`, `ASSEMBLY …`, `SOURCE …`, `IDENTITY freshness=…`, `STALE-OVERRIDE`, `CONTRACT-ACTUAL …` are all single-line text with fixed prefixes.

## 7. Unresolved risks

1. **A rebuild with equivalent content triggers `stale`**: any source newer than the DLL is refused even when the content is equivalent (for example a file restored by `git checkout`). `--allow-stale` can explicitly allow it, but that downgrades "evidence" to "claim".
2. **The timestamp criterion can be bypassed**: setting the source mtime back, or reading and writing on a file system with coarse time granularity or clock drift, may miss a `stale`; the coverage check still catches that case, but it can only detect "the old DLL lacks the new class", never "the class exists but there are fewer assertions".
3. **The very existence of `--allow-stale`**: if CI adds that switch by mistake the false PASS comes back; scripts must explicitly check the log for `STALE-OVERRIDE` (this repository's `verify-fast` does not add it).
4. **The contract lower bound only guarantees quantity**: weakly written assertions, or splitting one assertion into two, can fool `MinChecks`; code review is still required.
5. **Windows-only**: the path comparison, the apphost and the PowerShell regression script are all written for Windows; cross-platform support needs separate work.

## 8. The next project-level improvement most worth doing

Replace **mtime**-based freshness with a **content hash of the source tree**: SHA256 the `*.cs` / `*.csproj` files that take part in the build under `mapedit/src/ntl-mapedit` (excluding `bin/`, `obj/`) after sorting them by relative path, and write that hash into the assembly (`AssemblyMetadata`) or into a `.identity.json` next to the build output.

Rationale:

- eliminates risk 1 (an equivalent-content rebuild no longer misfires);
- eliminates risk 2 (changing mtime can no longer bypass the identity check);
- comparable across machines and directories, and a publish package can carry the evidence of "which source built this DLL";
- does not conflict with the gatekeeper's "the path is the only authority": the path proves "this is what was loaded", the hash proves "it is the product of the current source".

Second choice: wire the automatic derivation of `--expect-assembly` (the `ntl-mapedit.dll` under `AppContext.BaseDirectory`) together with the full self-test into the pre-release checks of `tools\package.ps1`, so problems such as "an old DLL is sitting in the publish package" do not reach users.

