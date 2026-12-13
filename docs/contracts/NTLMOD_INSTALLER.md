# NTLMOD Workspace Installer and Coexistence (Proposed)

| Field | Value |
|---|---|
| Status | **Proposed — Not Approved — Not Frozen** |
| Scope | P3-R7–R9 Task148 and Task149, Task150 integration |
| Runtime owner | `NtlmodWorkspaceInstaller` and `NtlmodWorkspaceCoexistenceAnalyzer` |

This document records the current implementation boundary. It does not approve or freeze a Workspace layout, receipt format, load order, overwrite rule, or NTLMOD container contract.

## Managed installation

The current installer validates a Workspace through `NtlmodWorkspace.Open`, checks its metadata schema through `NtlmodWorkspaceSchemaVersion`, reads packages through `NtlmodContainerReader`, and projects the candidate's verified file inventory onto the current `NtlmodResourceManager.BuildIndex` result. It accepts only a validated non-legacy NTLMOD package with a valid Mod identity and SemVer. Required manifest resources must be present in the package. `NtlmodIntegrity.BuildFromStream` verifies file entries on the same open package stream. Staging repeats the bounded reader's length and CRC checks, compares the resulting SHA-256 and verifies the filesystem tree before publication.

Managed payloads are proposed to live at `mods/<manifest-id>`. The installer keeps a local receipt at `.ntl/installer/receipts/<manifest-id>.json`, containing the installed version, relative file paths, lengths, SHA-256 values, and directories. These hashes detect byte changes; they do not authenticate a publisher and are not signatures.

Install refuses an existing target or the same Mod identity in another Workspace directory. Update requires a valid receipt and an unchanged managed tree. A higher SemVer may replace the tree transactionally. A same-precedence version with identical file content is a no-op; different bytes at the same version are refused. Downgrades are refused by the current proposed policy. Identity changes are rejected. Uninstall requires the same receipt and a complete tree match; unknown, added, deleted, modified, locked, or reparse entries block removal.

Potential resource and dependency conflicts are analyzed through `NtlmodWorkspaceCoexistenceAnalyzer` before publication and returned to callers. A conflict is diagnostic information only. It does not grant permission to overwrite another Mod, and this installer does not choose a load order or delete conflicting resources.

## Transaction and recovery model

Each operation uses an exclusive per-Workspace lock and a journal beneath `.ntl/installer/transactions/<guid>/journal.json`. Staging and backup directories are inside that transaction directory. The current journal states are:

| State | Meaning |
|---|---|
| `preparing` | The first journal was published. Package staging may be incomplete. The target has not been intentionally moved. |
| `prepared` | All staged files were written and verified; publication has not been recorded. |
| `old-moved` | During update or uninstall, the prior managed directory was moved to the transaction backup. |
| `publishing` | The publication intent is journaled immediately before the new directory rename. |
| `new-moved` | The verified staged tree was renamed to the managed target. |
| `receipt-published` | Receipt publication/removal completed; the journal still requires commit. |
| `committed` | Journal replacement returned successfully. Recovery verifies the published result and cleans the remaining scratch. |

Install, Update and Uninstall use one commit barrier. Setting the next state in memory or flushing a temporary file does not cross the barrier. Only the successful atomic replacement of `journal.json` with the committed document permits post-commit handling. A write or replacement failure returns exit 3 and invokes recovery using the published document. A leftover temporary journal cannot authorize cleanup. Recovery moves a verified new tree back into staging before restoring the original backup, then restores the receipt. Retrying after the original tree has already been restored can finish the receipt and cleanup steps.

Recovery validates the operation, state, transaction ID, paths, receipt presence flags, SemVer, inventories, hashes and current disk evidence before moving live data. Install has only a new receipt and never reaches `old-moved`. Update needs both receipts and a strictly higher version. Uninstall has only an old receipt and never reaches `publishing` or `new-moved`. Duplicate JSON fields, missing active journals, unexpected links and unverifiable paths stop recovery with fatal diagnostics. Preserve these materials for review. A validated journal remains in place during payload cleanup.

| Outcome | Exit | Changed | Recovered |
|---|---:|---|---|
| Failed before commit, rollback finished | 3 | false | true |
| Rollback incomplete | 3 | false | false |
| Commit published, cleanup completed (including a handled interruption) | 0 | true | false |
| Commit published, cleanup requires retry | 3 | true | false |
| Explicit recovery completed a pending transaction | 0 | false | true |

The table assumes no earlier pending operation was recovered in the same call. `Changed` records commitment of the requested operation. A pending transaction can still have provisional files on disk. `Recovered` records a completed recovery during the call. Retry after clearing the obstruction when the result reports `INST-RECOVERY-REQUIRED`.

### Process interruption matrix

The durable evidence is the published journal, inventories and live paths. Rollback and cleanup have recoverable physical boundaries without new public journal states.

| Last published state | Install | Update | Uninstall | Recovery before returning success |
|---|---|---|---|---|
| Uninitialized | No mutation | No mutation | No mutation | Remove only an otherwise empty proven directory and any exact, bound preparing candidate. Preserve ambiguous paths. |
| preparing | Optional partial stage | Optional partial stage | No stage | Verify original tree and receipt if present. Verify closed stage entries by hash and the single in-progress file by handle identity. |
| prepared | Stage | Stage, old target or backup | Old target or backup | Restore the backup if the old rename already happened. |
| old-moved | Invalid | Old backup plus new stage | Old backup, receipt may already be gone | Verify and restore backup and original receipt. |
| publishing | Stage or new target | Stage or new target, old backup | Invalid | Move a verified provisional target back into staging first. |
| new-moved | New target | New target, old backup | Invalid | Accept the receipt on either side of its atomic replacement. Undo provisional publication. |
| receipt-published | New target and receipt | New target and receipt, old backup | Target and receipt absent, old backup | Roll back even when a complete committed candidate exists. |
| Rolling back | No live target after reversing rename | Restore old tree before old receipt | Restore old tree before old receipt | Repeated recovery can continue after each reversal. Never replace an unexpected live tree. |
| committed | New tree | New tree, possibly partial old backup | No live target, possibly partial old backup | Verify final receipt and tree, then only remove known, hash-verified backup entries. |
| Cleaning up | Known stage on abort | Known stage on abort or backup after commit | Backup after commit | Keep published journal through payload removal. Complete only empty proven directories after journal removal. |
| Blocked | Preserve | Preserve | Preserve | Return fatal diagnostics. After resolving the named obstruction, call Recover again. A subsequent clean Recover reports Recovered=false. |

### Windows ownership and replacement checks

A Workspace coordination lease precedes the existing installer share lock. The application acquires both synchronously without indefinite waits. The lock handle opens a verified existing file or exclusively creates a missing one. The installer checks identity, type, single-link count and empty content, rejects reparse points, and denies sharing for the operation. Cooperating readers never create either a lock file or an installer folder. The OS releases ownership on process exit.

The transaction directory uses exclusive Windows creation. A collision never authorizes adoption or cleanup. A sibling proof contains the transaction ID, the directory's volume/file number and creation time, and the initial journal digest. `.initializing` covers first publication. `.active` requires a published journal. `.cleaned` covers the final empty-directory and proof removals. An interruption between directory creation and recording its identity leaves an unproven directory for review.

The `stage.id` record binds the new directory to the transaction across renames. While one staging file is open, `entry.id` binds that relative path to the exact file identity. Once the file is flushed and closed the record is removed. If a process dies during writing, recovery may remove that partial file only after checking both records. All other remaining files must match the receipt by length and SHA-256. A short write before entry identity publication or a mismatched identity requires review. Successful recovery during failed initialization sets Recovered even though the operation returns exit 3.

R8 journals remain readable. When completing a legacy transaction the new completion proof uses the digest of its normalized preparing state, so another interruption before journal removal can be retried. A partial legacy file without provable ownership is retained for review. Complete proposed R9 transactions before reverting to an older application.

Journal and receipt candidates use `.tmp-<transaction-id>`. Recovery requires a legal next journal with the same identity and inventory, or an exact receipt matching the operation. An R8 temporary journal with a random suffix still needs a byte-exact next state. Unbound receipt files, partial documents, multiple independent transactions, invalid proofs and unexpected entries are preserved for inspection. Temporary files never prove commitment.

Windows handles pin plain ancestor directories during mutations. Source renames and removals use handles opened without following reparse points and recheck object identity or expected bytes. Cleanup visits only the validated inventory and removes directories non-recursively. An unrelated process racing the final destination name check and an atomic replacement remains outside the cooperating lock protocol. Metadata, directory tokens and local hashes do not defend against arbitrary simultaneous writes by an account that can control the Workspace. No guarantee is made for host power loss.

The current implementation relies on staging and targets being on the same filesystem so directory rename is atomic. The Workspace `.ntl` and `mods` directories must be plain directories, not reparse points. A persistent lock file remains under `.ntl/installer`; the OS share lock, not file existence, indicates an active operation. File contents are flushed before rename, and process interruption is covered by tests; power-loss durability of directory metadata and renames has not been verified.

## Read-only coexistence analysis

`NtlmodWorkspaceCoexistenceAnalyzer` accepts validated `NtlmodWorkspaceMod` values and optionally an in-memory `NtlmodWorkspaceResourceIndex`. It reports duplicate Mod identities, resource path and case conflicts, missing declared resources, manifest conflicts, dependency resolution findings, and explicit priority comparisons. Results have deterministic ordering. Priority values are input-only and are never persisted. A higher numeric priority is reported as a potential precedence suggestion; it is not an approved winner or write authorization.

The `--workspace-conflicts <root>` CLI builds an in-memory index and reports these diagnostics as JSON. It does not write the Workspace or a cache.

## Integration evidence

Run `tools/installer-security-test.ps1` without flags for the independent-process interruption matrix, lock contention, path substitution, directory collisions, unknown temporary files and R8 recovery. The `-PathsOnly` option runs a development subset. Run `tools/workspace-installer-test.ps1` for commit/rollback faults and invalid journals. Run `tools/ntlmod-e2e-test.ps1` on Windows with PowerShell 7, the .NET 9 SDK and `NTL_UTMT_DIR` configured. It builds the real GUI CLI entry point, packs temporary sources, verifies and extracts their contents, and exercises the Builder installer API. It also terminates a worker between flushing and replacing the commit journal. The tests use temporary Workspaces. Interactive GUI and game lifecycles are outside this suite.

## Current limits

- Receipts and journals are local metadata, not signed trust records. A party able to rewrite both installed files and receipts is outside this integrity check's protection boundary.
- The current implementation refuses downgrade and same-version byte replacement; any different policy needs an explicit future decision.
- No game directory, save, `data.win`, or user Mods are read or modified by the installer.
- The implementation and tests are Windows-hosted in this task. No non-Windows exclusivity or reparse behavior is claimed.
- No persistent load order, automatic conflict resolution, publisher identity, signature verification, or cross-Workspace deployment is defined here.
