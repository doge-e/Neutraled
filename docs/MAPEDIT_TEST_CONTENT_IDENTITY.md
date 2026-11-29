# MER Self-Test Assembly Content Identity Verification (Task 11)

Date: 2026-11-21  Baseline commit: `fb1aafc` (`main`, `origin/main` ahead 14)  Environment: Windows + .NET 9 (`C:\Users\doge_e\.dotnet`)

## 0. One-Sentence Conclusion

Whether `mapedit mapedit-test` actually runs "the assembly built from the current source" was decided by **file timestamps** in Task 10; Task 11 replaces that with a **source content manifest**:
at build time a `rel|size|sha256` manifest of the 96 `.cs` / `.csproj` files under `mapedit/src/ntl-mapedit` is compiled into `ntl-mapedit.dll` (algorithm name `manifest-sha256-v1`),
and at run time the same manifest is recomputed and compared line by line. **Content mismatch → refuse to run and return exit code 3**; **only file timestamps changed → allow**;
old DLLs are still refused, the load-path check, the coverage contract and `--expect-assembly` are all kept, and `--allow-stale` cannot bypass the guard or the "no embedded manifest" case.

## 1. Why the mtime Criterion Had to Go

The Task 10 criterion was `SOURCE.newest > dll.LastWriteUtc + 2s → stale`, which is essentially "refuse if the source is newer than the DLL". It had two holes in opposite directions:

1. **False rejection**: `touch`-ing a source file (not a single byte of content changed) would get a correct new build rejected — checkouts on CI, unpacking, and `git archive` extraction can all refresh mtimes.
2. **False acceptance**: conversely, if the content changed but the DLL's mtime was pulled forward (copy preserving timestamps, `Copy-Item`, some packaging/incremental tools), the criterion considered "the DLL is not stale" and allowed it through,
   so the Task 09 failure mode of "PASS without the new assertions running" reappeared in another form.

The task statement is explicit: file timestamps alone must not be treated as a reliable build identity, and diagnostics alone must not be printed without preventing a false pass. So the criterion became **content** — which has nothing to do with mtime, checkout method, or commit time.

## 2. Baseline Verification

- Repository: `C:\Program Files (x86)\Steam\steamapps\common\DELTARUNE\Neutraled`; branch `main` @ `fb1aafc`; `origin/main..HEAD` = 14, `HEAD..origin/main` = 0; remote `git@github.com:doge-e/Neutraled.git`.
- The working tree had only two **user-untracked files**: `docs/REVIEW_BUNDLE_CACHE_FP.md`, `index/entities.json` — read-only, untouched and uncommitted throughout this round.
- Protection boundary (never touched): `bin\ntl-gui.exe` (64,185,267 B / 2026-11-19 22:05:20), the official release directory, the five chapters' `data.win`, user saves, `dr.ini`, `mods.off\`, the user index and the investigation snapshot; nothing was pushed and no tag was created.
- Existing chain audited:
  - `gui/Program.cs` calls `SelfTestGuard.Ensure` before forwarding `mapedit-test` to `NtlMapEdit.Program.Main` (the Task 10 guard: coverage + path);
  - `mapedit/src/ntl-mapedit/MapeditSelfTest.cs`'s `CheckAssemblyIdentity` prints `ASSEMBLY` / `SOURCE` / `IDENTITY`, and the `Groups` table carries the `MinChecks` contract;
  - `mapedit/src/ntl-mapedit/SelfTestIdentity.cs` handles the assembly description, source-tree location and mtime freshness;
  - `tools/selftest-identity-test.ps1` had 6 isolated scenarios; `tools/verify-fast.ps1` has 4 items (item 4 is this regression).

## 3. Identity Algorithm: `manifest-sha256-v1`

### 3.1 Source Files Taking Part in the Identity (Scope and Exclusion Rules)

- Root directory: `mapedit/src/ntl-mapedit` (constant `SourceIdentity.ProjectRelDir`); traversed recursively.
- Only `.cs` and `.csproj` are collected (`IsSourceFile`); currently **96 files** were measured.
- Any `bin/`, `obj/` directory is excluded (`IsExcluded`: normalize to `/`, then check prefix or containment) — so that build intermediates and the auto-generated `SourceIdentity.g.cs` do not enter the manifest; otherwise "generating the manifest" would count itself and always contradict itself.
- Relative paths are unified to `/` separators and are relative to `mapedit/src/ntl-mapedit` (never written to disk or committed).

### 3.2 Normalization, Ordering, Manifest and Identity Value

- **Line-ending normalization**: each file's bytes first have CRLF / lone CR turned into LF (handled at the byte level, so UTF-8 continuation bytes ≥0x80 are not damaged). Thus "the same source checked out on Windows (CRLF) and the repository blob (LF)" get the same identity and no false alarm comes from the checkout method.
- **Per-file entry**: `rel|size|sha256`, where `size` is the normalized byte count and `sha256` is uppercase hexadecimal.
- **Ordering**: sorted by `RelPath` with `string.CompareOrdinal` (**the same rule** at build time and at run time), to avoid culture-dependent ordering differences in locales such as Chinese/Turkish.
- **Manifest** = each line's `entry + \n` concatenated; **identity** = `SHA256(UTF8(manifest))`, i.e. `ManifestHash`.
- An empty manifest is treated as invalid (`TryParseManifest` fails; `Compare` returns `NoEmbedded`), preventing "no source collected but the hash of an empty string computed" from being accepted as a valid identity.

### 3.3 Generated at Build Time and Bound to the Assembly

`mapedit/src/ntl-mapedit/ntl-mapedit.csproj` gains an **inline RoslynCodeTaskFactory task** (no NuGet dependency):

```xml
<UsingTask TaskName="NtlGenerateSourceIdentity" TaskFactory="RoslynCodeTaskFactory"
           AssemblyFile="$(MSBuildToolsPath)\Microsoft.Build.Tasks.Core.dll">
  <ParameterGroup>
    <SourceDir ParameterType="System.String" Required="true" />
    <OutputFile ParameterType="System.String" Required="true" />
    <Algorithm ParameterType="System.String" Required="true" />
    <ProjectRelDir ParameterType="System.String" Required="true" />
  </ParameterGroup>
  <Task><Code Type="Fragment" Language="cs"><![CDATA[ … ]]></Code></Task>
</UsingTask>

<Target Name="GenerateSourceIdentity" BeforeTargets="BeforeCompile;CoreCompile"
        Inputs="@(SourceIdentityInput)" Outputs="$(SourceIdentityFile)">
  …
</Target>
```

What the task does: `Directory.GetFiles` recursively collects `.cs`/`.csproj` → normalize + SHA256 → sort by `CompareOrdinal` → write `obj\<Configuration>\<TargetFramework>\SourceIdentity.g.cs`. The generated output looks like:

```csharp
// <auto-generated>
// Generated by the GenerateSourceIdentity target in ntl-mapedit.csproj; do not edit by hand.
// Manifest hash = SHA-256(UTF-8(each line 'relpath|bytes|SHA-256' + LF)); line endings are normalized to LF.
// </auto-generated>
namespace NtlMapEdit;

internal static class SourceIdentityInfo
{
    public const string Algorithm = "manifest-sha256-v1";
    public const string ProjectRelDir = "mapedit/src/ntl-mapedit";
    public const int FileCount = 96;
    public const string ManifestHash = "EFC693541874E41D965F5E54EDCCFD84D4AF199DED8F7545F293A140C2C05B3B";
    public const string Manifest =
        "D3D12Compat.cs|…|…\n" +
        "…";
}
```

That file takes part in compilation through `<Compile Include="$(SourceIdentityFile)" />`, so the manifest constants are **compiled into the dll's metadata** — they live and die with the assembly:
replace the dll and the manifest is replaced; no external manifest file is needed, the source tree does not have to ship with it, and there is no intermediate state where "the manifest and the assembly are out of sync".
The identity value is taken from "content" rather than "commit id", so building before committing, `git commit --amend` and repackaging never cause a false alarm; rebuilding the same source yields the same hash.

### 3.4 Runtime Comparison and Output

`gui/SelfTestGuard.Ensure` (the GUI side, which runs before any logic of the DLL under test):

1. The type `NtlMapEdit.SelfTestIdentity` must exist → otherwise this is an old build or a replaced copy;
2. `NtlMapEdit.SourceIdentityInfo` must exist, `ManifestHash` must be 64 hex digits, `FileCount > 0` → otherwise "the build-time generation step did not take effect" and content verification would be a mere formality;
3. `asm.Location` must equal `Path.Combine(AppContext.BaseDirectory, "ntl-mapedit.dll")` → prevents "the expected directory holds a new dll while an old dll elsewhere is actually loaded".

`MapeditSelfTest.CheckAssemblyIdentity` (the mapedit side) prints and decides:

```text
ASSEMBLY path=… bytes=1595392 sha256=16B3AE41… mtime=2026-11-21T06:41:15Z fileVersion=1.2.0.0 product=1.2.1+fb1aafc…
CONTENT algorithm=manifest-sha256-v1 embedded-files=96 embedded-hash=EFC69354…
SOURCE root=…\Neutraled\mapedit\src\ntl-mapedit files=96 hash=EFC69354…
IDENTITY identity=content-match freshness=fresh detail=source content matches the manifest embedded in the assembly (96 files)
MTIME detail=… (diagnostic only: when the content matches, a newer mtime no longer blocks)
```

On mismatch up to 12 differences are appended, in the format `changed: <rel> (<old bytes> → <new bytes>)` / `added: <rel>` / `removed: <rel>`, plus "manifest <old hash> → <new hash>, N differences".
The mtime criterion (`SelfTestIdentity.Evaluate`) is kept but demoted to the **diagnostic line** `MTIME detail=` and no longer blocks. The source tree is located only by walking up at most 8 levels from `AppContext.BaseDirectory`, **with no fallback to the current working directory** (the Task 10 lesson: the isolated harness's cwd often points at the real repository, and a fallback would misjudge).

### 3.5 Failure Policy at a Glance

| Situation | Behavior | Exit code |
| --- | --- | --- |
| Source content differs from the embedded manifest (`content-mismatch`) | Refuse, list the differences and the fix | `3` (0 only with `--allow-stale`, leaving a `STALE-OVERRIDE` marker) |
| The assembly has no embedded manifest (`no-embedded`) | Refuse; `--allow-stale` **cannot** allow it | `3` |
| Source tree not found (`no-source-tree`) | Allow (release build / a copy outside the repository) | `0` |
| `--expect-assembly` does not match the actual path | Refuse; `--allow-stale` **cannot** allow it | `3` |
| Guard: missing identity type / missing manifest / path mismatch | Refuse; `--allow-stale` **cannot** allow it | `3` |
| A group has fewer assertions than its `MinChecks`, or an assertion fails | `MAPEDIT-TEST FAIL` | `1` |

### 3.6 Why `--allow-stale` Cannot Bypass the Guard

`--allow-stale` is parsed on the mapedit side, while the guard runs on the GUI side before forwarding — the old dll's `Program.Main` never gets a chance to see this switch.
In this round the measured `case10b` (old dll + `--allow-stale`) still gave `exit=3` with no `MAPEDIT-TEST PASS`.

## 4. Actual Changes (`git diff --numstat`)

| File | Change | Size |
| --- | --- | --- |
| `mapedit/src/ntl-mapedit/SourceIdentity.cs` | Added | 237 lines / 11,076 B |
| `mapedit/src/ntl-mapedit/ntl-mapedit.csproj` | +138 / −0 | 169 lines / 9,852 B |
| `mapedit/src/ntl-mapedit/MapeditSelfTest.cs` | +101 / −9 | 3,983 lines / 286,410 B (identity group MinChecks 26→27, 16 new `content:` assertions, `CheckAssemblyIdentity` rewritten) |
| `gui/SelfTestGuard.cs` | +49 / −6 | 140 lines / 7,281 B |
| `tools/selftest-identity-test.ps1` | +149 / −57 | 240 lines / 13,722 B (6 → 12 scenarios, UTF-8 BOM + CRLF) |
| `mapedit/README.md` | +1 / −1 | Self-test baseline 939 → 955 |

`gui/Program.cs` was not changed (the Task 10 forwarding logic was already in place). `SourceIdentity.g.cs` is generated only under `obj/` and is not committed.

## 5. Verification (All Inside an Isolated Directory)

Working directory `C:\Users\doge_e\Desktop\aiwork\out\Neutraled2\content-identity\`; the regression script's harness and logs all land in `%TEMP%\ntl-selftest-content-identity-<pid>\`,
and the timestamps or contents of the repository's build outputs are not modified, nor is a failure manufactured by renaming repository directories.

### 5.1 Build (mapedit First, Then gui; the Order Cannot Be Swapped)

```text
dotnet build mapedit/src/ntl-mapedit/ntl-mapedit.csproj -c Release   → 0 errors, 4.86 s
dotnet build gui/Neutraled.Gui.csproj -c Release                    → 0 errors, 2.93 s
```

The output `gui\bin\Release\net9.0-windows\ntl-mapedit.dll` = **1,595,392 B**, sha256 `16B3AE41…`, mtime `2026-11-21T06:41:15Z`, embedded manifest 96 files / `EFC69354…`.
Building only `ntl-mapedit.csproj` does not update the copy in the GUI directory, so the order must be mapedit first and gui second (the mapping is described in the Task 10 document).

### 5.2 Happy Path

| Command | Result |
| --- | --- |
| `--filter identity --print-contract` | **34 PASS / 0 FAIL**, `CONTRACT group=identity checks=34 min=27`, exit 0 |
| Full `--print-contract` | **955 PASS / 0 FAIL / 0 SKIP** (939 + 16 content assertions), `MAPEDIT-TEST PASS`, exit 0 |
| `--filter ui-feedback` | **96 PASS**, `dpiplace:` appears 15 times |
| `--filter roomrefs` | **133 PASS**, `dpiplace:` appears **0** times (filter isolation still works) |

### 5.3 Regression Script, 12 Scenarios (12/12 PASS on Both pwsh 7 and Windows PowerShell 5.1)

| # | Scenario | Expected | Measured |
| --- | --- | --- | --- |
| 1 | Normal run inside the repository | `GUARD ok` + `content-match` + PASS | exit 0 |
| 2 | Isolated copy (gui/bin copy + a full 96-file source copy) | Allow, proving the criterion is content rather than location | exit 0 |
| 3 | Only source mtimes pushed 5 minutes newer than the dll | Allow (`freshness=stale` is diagnostic only) | exit 0 |
| 4 | Same-length byte change in one source file (`public`→`publik`) | Refuse and point out `changed:` | exit 3 |
| 5 | Content restored, timestamp set to now+10min | Allow (equivalent content is not a false alarm) | exit 0 |
| 6 | Add `ExtraProbe.cs` | Refuse and point out `added:` | exit 3 |
| 7 | Same harness plus `--allow-stale` | Allow + `STALE-OVERRIDE` | exit 0 |
| 8 | Remove the source tree from the harness | `identity=no-source-tree` + allow | exit 0 |
| 9 | `--expect-assembly` pointing at a nonexistent path | Refuse | exit 3 |
| 10 | Old assembly (built from `127d9b9`, no `SelfTestIdentity`) | `GUARD problem` + refuse | exit 3 |
| 10b | Old assembly + `--allow-stale` | Still refused (the guard cannot be bypassed) | exit 3 |
| 11 | Task 10 assembly (`fb1aafc`, has the marker but no manifest) | Point out "no source manifest" + refuse | exit 3 |

Scenarios 7/8 deliberately create "manifest mismatch / no source tree", and the identity group's own live consistency assertions necessarily fail in that situation, so those two instead run the environment-independent `pipette` group and verify only the allow policy itself.

### 5.4 Key Evidence (Verbatim Log Excerpts)

Content changed (scenario 4):

```text
GUARD content=manifest-sha256-v1 files=96 hash=EFC693541874E41D965F5E54EDCCFD84D4AF199DED8F7545F293A140C2C05B3B
IDENTITY identity=content-mismatch freshness=stale detail=source content does not match the manifest embedded in the assembly: manifest EFC69354… → 71C603B3…, 1 difference
  changed: SourceIdentity.cs (11076 → 11076 bytes)
MAPEDIT-TEST FAIL: source content does not match the manifest embedded in ntl-mapedit.dll; refusing to run (otherwise a false PASS would be printed)
```

Added file (scenario 6): `added: ExtraProbe.cs`, manifest hash `EFC69354… → 472CB504…`, likewise exit 3.

Old assembly (scenario 10) — two problems, one saying the identity marker is missing and one saying the manifest is missing:

```text
GUARD content=<none> files=0 hash=-
GUARD problem: the loaded ntl-mapedit.dll has no NtlMapEdit.SelfTestIdentity: this is an old build or a replaced copy; its mapedit-test does not know --expect-assembly / --print-contract and would silently skip the new assertions and print a false PASS
GUARD problem: the loaded ntl-mapedit.dll has no NtlMapEdit.SourceIdentityInfo: no source manifest was generated at build time, so it cannot be proven by content that it was built from the current source (old build, or the GenerateSourceIdentity target was skipped)
MAPEDIT-TEST FAIL: refusing to run the self-test (the loaded ntl-mapedit.dll does not match the current source)
```

The Task 10 assembly (scenario 11) has only the second problem left, showing that the third check works independently:

```text
GUARD problem: the loaded ntl-mapedit.dll has no NtlMapEdit.SourceIdentityInfo: no source manifest was generated at build time, so it cannot be proven by content that it was built from the current source (old build, or the GenerateSourceIdentity target was skipped)
MAPEDIT-TEST FAIL: refusing to run the self-test (the loaded ntl-mapedit.dll does not match the current source)
```

Only timestamps changed (scenario 3) — allowed, with the mtime conclusion left in the diagnostic line:

```text
IDENTITY identity=content-match freshness=stale detail=source content matches the manifest embedded in the assembly (96 files)
MTIME detail=source is newer than the assembly: …/SourceIdentity.cs @ 2026-11-21T06:46:15Z > assembly @ 2026-11-21T06:41:15Z (source newer by 300 s) → an old DLL would lack the new assertions (diagnostic only: when the content matches, a newer mtime no longer blocks)
PASS content: changing only the mtime does not change the content identity (timestamps are no longer the criterion)
MAPEDIT-TEST PASS
```

### 5.5 `tools/verify-fast.ps1`

```text
Result: 4/4 PASS (18.1 s)
(no deployment, the game was not launched, bin/ and the official release directory were not modified)
```

Item 4 is this regression; without `-OldAssembly` / `-NoContentAssembly` those two scenarios print `[SKIP]` and the script still passes 9/9.

## 6. Unresolved Risks and Boundaries

1. **Incremental builds still use timestamps to decide "whether to regenerate the manifest"** (MSBuild `Inputs`/`Outputs` semantics). If the source content changes while the mtime does not move forward (for example a script replaces the content but keeps the timestamp),
   the manifest may not be regenerated → at run time the computed new content ≠ the embedded old manifest → **conservative refusal**, never a false pass; the fix is `dotnet build -t:Rebuild` or deleting `obj/`. This is a "false alarm" rather than a "missed detection", which is the right direction.
2. **Only `mapedit/src/ntl-mapedit` is covered**: source changes in `gui/`, `builder/`, `studio/` do not change the manifest; pointing `$(NTL_UTMT_DIR)` at a different UTMT version does not change the manifest either.
   In other words "assembly identity" is exact, but "identity of the whole build chain" is still incomplete.
3. **The source tree is located only by walking up from `AppContext.BaseDirectory` (at most 8 levels), with no fallback to cwd**. When it is not found, `no-source-tree` allows the run — a compatibility path kept for release builds/copies outside the repository;
   for "copy the dll into a directory without a source tree and run it", content verification cannot do anything and only `--expect-assembly` can constrain the path.
4. **`--allow-stale` is still an escape hatch**: it cannot get past the guard, a missing manifest or a path mismatch, but it can allow "content mismatch". CI must never pass it; the regression script has already asserted that "allowing still leaves a `STALE-OVERRIDE`".
5. **The manifest is compiled into the dll in plaintext**: anyone able to change the dll can also change the manifest. This mechanism guards against "using an old build by mistake", not against deliberate tampering (that is a signing/supply-chain problem).
6. **Single-file publishing is unaffected**: the manifest constants live in the dll's metadata and ship with the single-file bundle; a release build has no source tree → it takes the `no-source-tree` allow path.

## 7. Maintenance Cost and Compatibility

- The added build step is an inline MSBuild task, **with no NuGet dependency**, and does not change the packaging flow; `SourceIdentity.g.cs` exists only in `obj/` and enters neither the repository nor the release package.
- As long as a new `.cs` / `.csproj` is placed under `mapedit/src/ntl-mapedit` it automatically enters the manifest, **with no file list to maintain**; the same holds for deletions.
- `MinChecks` still has to be filled in by hand at about 80% of the measured count (identity 34 → 27). Remember to update it when adding a group or substantially changing the assertion count, otherwise the contract becomes lax.
- Compatibility: the semantics of `--filter` / `--print-contract` / `--allow-stale` / `--expect-assembly` are unchanged; only two diagnostic output lines and one refusal condition were added.
- Running cost: a single SHA-256 per file over 96 files (about 1.1 MB of source in total) is negligible on a 1.6 MB dll startup path; the whole `--filter identity` group of 34 assertions still runs in seconds.

## 8. The Project-Level Improvement Most Worth Doing Next

Generalize "source content identity" from mapedit into **a manifest of the whole build chain's outputs**: besides `mapedit/src/ntl-mapedit`, also record source manifests for `gui/`, `builder/`, `studio/` and the assembly versions of key third-party dependencies (UTMT),
so that one self-test run proves "the same current build is what ran" instead of proving only one layer of it. Also worth adding two hard assertions at the end of `tools/verify-fast.ps1`:
the full self-test is ≥ 955 PASS with 0 FAIL, and `STALE-OVERRIDE` appears 0 times in the log — this prevents the baseline numbers and the strength of the protection from quietly regressing.

## 9. Reproduction Commands

```powershell
$env:DOTNET_ROOT = "C:\Users\doge_e\.dotnet"
$env:NTL_UTMT_DIR = "C:\Program Files (x86)\Steam\steamapps\common\DELTARUNE\UTMT"
$repo = "C:\Program Files (x86)\Steam\steamapps\common\DELTARUNE\Neutraled"
$src  = "C:\Program Files (x86)\Steam\steamapps\common\DELTARUNE\chapter1_windows\data.win"

dotnet build "$repo\mapedit\src\ntl-mapedit\ntl-mapedit.csproj" -c Release
dotnet build "$repo\gui\Neutraled.Gui.csproj" -c Release

$exe = "$repo\gui\bin\Release\net9.0-windows\ntl-gui.exe"
& $exe mapedit mapedit-test $src "$env:TEMP\ntl-work" --filter identity --print-contract
& $exe mapedit mapedit-test $src "$env:TEMP\ntl-work" --print-contract

# regression (optional samples are in the script's header comment)
& "$repo\tools\selftest-identity-test.ps1" -OldAssembly <old dll> -NoContentAssembly <task 10 dll>
```
