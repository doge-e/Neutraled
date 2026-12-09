# NLS Writeback Plan (Task134 D1) — memory-only proposal

Status: **Proposed — Not Approved — Not Frozen**

This document describes the Task134 D1 **memory-only** writeback plan implemented in
`builder/NlsWritebackPlan.cs`. It is a bounded proposal for how a future file writer could
consume a conversion result *without* this pass enabling file write-back. It is **not** a
decision record, it does **not** approve file write-back, and nothing here claims that a
conversion round trip is byte-for-byte lossless.

Actual writing to disk remains **BLOCKED**:

- **B-03 (project lock protocol)** is not approved, so there is no approved way to make a
  read-modify-write cycle atomic with respect to the project tree.
- **C-04 (writeback semantics)** is still Proposed, so decisions such as preserving unknown
  fields, encoding/BOM handling, newline normalization, backup/rollback and replacement
  strategy are not settled.
- **B-11 (unified diagnostic ordering)** is not approved, so this plan deliberately exposes
  only a *local* encounter order for carried diagnostic codes and never claims a product-wide
  diagnostic sort order.

See also `docs/contracts/NLS_CONVERSION.md`, `docs/contracts/NLS_SEMANTICS.md` and the
decision records under `docs/contracts/PROJECT_MODEL_DECISIONS.md`.

## Scope

In scope (implemented, tested):

1. A verifiable **source identity**: logical file name, decoded text, original bytes,
   SHA-256 over those bytes, line count, byte count and a minimal encoding marker
   (`utf-8` / `utf-8-bom`).
2. A **plan** computed purely in memory from the source identity plus either a
   `NlsConversionResult` (Task131-133) or an explicit output text + output IR.
3. A **deterministic line diff** (structured line changes plus a canonical unified diff
   string) that is byte-identical across two runs over the same input.
4. **Rejection gates** so a failed, partial, inconsistent or unverifiable conversion can never
   be mistaken for writable output.
5. A test `tools/nls-writeback-test.ps1` that links only `builder/Nls*.cs` and checks the
   above, including that no file is written while plans are computed.

Out of scope (and intentionally not implemented here):

- any call to `File.Write*`, `File.Replace`, `Directory.*`, `FileStream`, `StreamWriter` or
  any other persistent API;
- project locking, transactions, backups, rollback;
- deciding where the output lives, whether to replace the source file, or how to merge
  unknown fields of the target format;
- normalizing newlines or re-encoding the file on write;
- a global diagnostic ordering/severity protocol (B-11);
- claims of round-trip fidelity or production safety.

## Source identity

`NlsWritebackSource` is immutable and is created from text or from raw bytes:

- `FromText(file, text, language)`: the SHA-256 covers the UTF-8 encoding of `text`
  (no BOM); the text must already be the decoded source.
- `FromBytes(file, bytes, language)`: the bytes are cloned, a leading UTF-8 BOM is detected,
  the SHA-256 covers the **complete supplied bytes including the BOM**, and the decoded
  `Text` has the BOM removed. Invalid UTF-8 is rejected with `ArgumentException` because a
  line-level plan cannot be verified against undecodable bytes.

The logical file name is never an absolute host path in the tests and should not be; the
identity is an audit handle, not a write destination.

## Plan inputs and gates

`NlsWritebackPlanner.Plan(source, conversion, analysis = null)` and
`NlsWritebackPlanner.PlanFromOutput(source, outputText, outputIr, analysis = null,
diagnostics = null)` evaluate a **fixed gate order**. Each rejection produces exactly one
plan error diagnostic, so the primary failure code is stable:

1. no conversion result → `nls-writeback-rejected-not-deliverable`;
2. no source identity → `nls-writeback-rejected-source-mismatch`;
3. conversion not `Succeeded` / no output text / no output IR → `nls-writeback-rejected-not-deliverable`;
4. identity disagreement — output IR names another source file, the output IR source snapshot
   differs from the output text, or the analysis result names another file →
   `nls-writeback-rejected-source-mismatch`;
5. conversion or analysis carries an error diagnostic → `nls-writeback-rejected-diagnostics`;
6. output IR contains an unknown node kind, an undefined numeric kind, or an unmapped
   `syntaxKind` attribute → `nls-writeback-rejected-unknown-node`; otherwise structural IR
   validation failures → `nls-writeback-rejected-invalid-ir`;
7. output text empty while the source is not → `nls-writeback-rejected-empty-output`
   (an implicit whole-file deletion is refused; deleting a file would be a separate,
   explicitly approved operation);
8. otherwise the plan is `Ready`.

A rejected plan exposes `OutputText == null`, no structured changes, an empty unified diff,
`HunkCount == 0` and a single error diagnostic. This is deliberate: a caller that forgets to
check `Status` cannot accidentally write a failed conversion.

## Ready semantics

- `Status == Ready`, `OutputText` is the deliverable output, `OutputSha256Hex` is the SHA-256
  of its UTF-8 encoding.
- The structured diff compares **logical lines only** (line terminators are stripped). Line
  endings and the presence of a final newline are reported separately via
  `SourceLineEnding` / `OutputLineEnding` / `SourceFinalNewLine` / `OutputFinalNewLine`
  and the `nls-writeback-line-ending-changed` informational diagnostic; such a difference sets
  `HasChanges` but does not create diff lines.
- If the output is content-identical to the source the plan is still `Ready`: `Changes` is
  empty, `UnifiedDiff` is empty, `IsNoOp` is true and `nls-writeback-no-changes` is emitted.
  This is an explicit no-op, not a failure.
- Empty source plus empty output is the same explicit no-op (`Ready`, zero lines).
- Carried conversion/analysis warnings and infos (for example the dialogue opaque-control
  infos from Task133) are recorded in `AdvisoryDiagnosticCodes` and do **not** block a Ready
  plan; carried error codes are recorded in `BlockingDiagnosticCodes` (encounter order,
  de-duplicated) and block it.

## Deterministic diff

`NlsWritebackDiff` computes an LCS line diff (old lines × new lines) and renders:

- structured `NlsWritebackLineChange` entries (context / added / removed with 1-based source
  and output line numbers);
- a canonical unified diff string with `--- a/<file>`, `+++ b/<file>`, `@@ -l,c +l,c @@`
  hunk headers, three lines of context and hunk merging when changes are separated by at most
  twice the context size.

The same source identity and conversion result always produce identical structured changes,
identical diagnostics in identical order and identical unified-diff bytes. No global mutable
state is used.

Hard bounds: at most `NlsWritebackLimits.MaxDiffLines = 4000` lines per side and
`MaxDiffCells = 4000000` LCS cells. Beyond either bound the diff degrades to one whole-file
replace hunk and `nls-writeback-diff-fallback` (warning) is emitted; the plan stays
deterministic.

## Diagnostic codes

All codes use the `nls-writeback-` prefix. They are local to this planner.

| Code | Severity | Meaning |
| --- | --- | --- |
| `nls-writeback-plan-ready` | Info | The plan is ready; file write-back is still blocked. |
| `nls-writeback-no-changes` | Info | Output is content-identical to the source (explicit no-op). |
| `nls-writeback-line-ending-changed` | Info | Only line endings or the final newline differ. |
| `nls-writeback-rejected-diagnostics` | Error | Conversion or analysis carries an error. |
| `nls-writeback-rejected-not-deliverable` | Error | Conversion absent, partial, failed, or incomplete. |
| `nls-writeback-rejected-unknown-node` | Error | Unknown IR node kind or unmapped syntaxKind. |
| `nls-writeback-rejected-empty-output` | Error | Empty output over a non-empty source. |
| `nls-writeback-rejected-source-mismatch` | Error | Identity, snapshot or analysis disagree. |
| `nls-writeback-rejected-invalid-ir` | Error | Output IR fails structural validation. |
| `nls-writeback-diff-fallback` | Warning | Bounded diff limits exceeded; whole-file replace hunk. |

## Memory-only guarantee

`builder/NlsWritebackPlan.cs` uses only `System`, `System.Collections.Generic`,
`System.Collections.ObjectModel`, `System.Security.Cryptography` and `System.Text`; it does not
reference `System.IO` and contains no persistent API call. The acceptance test additionally
scans the implementation source for forbidden tokens and snapshots the temporary working
directory before and after the plan tests to prove that computing plans creates or modifies no
files.

## Test

```
powershell -NoProfile -ExecutionPolicy Bypass -File tools/nls-writeback-test.ps1
```

The script links only `builder/Nls*.cs`, writes to `%TEMP%/ntl-nls-writeback-test-*`, prints
`[PASS]/[FAIL] ` lines and ends with `RESULT: OK checks=<n> failures=0`; exit codes are
0 (all passed), 1 (failure), 2 (environment unmet). Current run: 85 checks, 0 failures.

## Blocked / not implemented

- **File write-back is BLOCKED** on B-03 (project lock protocol) and C-04 (writeback semantics).
  This pass provides no writer, no lock, no backup, no rollback and no atomic replace.
- Unknown-field preservation, encoding/BOM choice on write, newline normalization and the
  replacement strategy are C-04 decisions and are not made here.
- No product-wide diagnostic ordering is defined (B-11); `BlockingDiagnosticCodes` and
  `AdvisoryDiagnosticCodes` are encounter-ordered evidence lists only.
- `NlsWritebackPlan` is verified against the in-memory source identity; it does not prove that
  a file on disk still matches that identity at write time (that check belongs to the future
  locked write path).

## Integration notes for later compatibility tests

A future D2 compatibility test should:

1. Treat `plan.Ready` as a precondition and assert `plan.OutputText == null` for every
   rejected case, instead of constructing output text from the conversion result directly.
2. Assert determinism by generating the plan twice and comparing `UnifiedDiff` bytes,
   structured changes and diagnostic code order, not by comparing against a golden file that
   embeds unrelated diagnostic codes.
3. Verify that a rejected plan leaves the project tree unchanged (file count, names, lengths,
   hashes) even when a valid fixture is planned immediately afterwards.
4. Keep newline/BOM assertions at the identity level (`EncodingId`, `SourceLineEnding`,
   `SourceFinalNewLine`) rather than assuming the writer normalizes anything.
5. Not depend on a global diagnostic sort order; compare local encounter order only.
