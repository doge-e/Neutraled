# NTLMOD Workspace Installer and Coexistence (Proposed)

| Field | Value |
|---|---|
| Status | **Proposed — Not Approved — Not Frozen** |
| Scope | P3-R7 Task148 and Task149 implementation notes |
| Runtime owner | `NtlmodWorkspaceInstaller` and `NtlmodWorkspaceCoexistenceAnalyzer` |

This document records the current implementation boundary. It does not approve or freeze a Workspace layout, receipt format, load order, overwrite rule, or NTLMOD container contract.

## Managed installation

The current installer validates a Workspace through `NtlmodWorkspace.Open`, checks its metadata schema through `NtlmodWorkspaceSchemaVersion`, reads packages through `NtlmodContainerReader`, and derives resources through `NtlmodResourceManager.BuildIndex`. It accepts only a validated non-legacy NTLMOD package with a valid Mod identity and SemVer. Required manifest resources must be present in the package. Every payload entry is read through the bounded container reader, including its length and CRC checks, and is hashed with SHA-256 before staging.

Managed payloads are proposed to live at `mods/<manifest-id>`. The installer keeps a local receipt at `.ntl/installer/receipts/<manifest-id>.json`, containing the installed version, relative file paths, lengths, SHA-256 values, and directories. These hashes detect byte changes; they do not authenticate a publisher and are not signatures.

Install refuses an existing target. Update requires a valid receipt and an unchanged managed tree. A higher SemVer may replace the tree transactionally. A same-precedence version with identical file content is a no-op; different bytes at the same version are refused. Downgrades are refused by the current proposed policy. Identity changes are rejected. Uninstall requires the same receipt and a complete tree match; unknown, added, deleted, modified, locked, or reparse entries block removal.

Potential resource and dependency conflicts are analyzed through `NtlmodWorkspaceCoexistenceAnalyzer` before publication and returned to callers. A conflict is diagnostic information only. It does not grant permission to overwrite another Mod, and this installer does not choose a load order or delete conflicting resources.

## Transaction and recovery model

Each operation uses an exclusive per-Workspace lock and a journal beneath `.ntl/installer/transactions/<guid>/journal.json`. Staging and backup directories are inside that transaction directory. The current journal states are:

| State | Meaning |
|---|---|
| `preparing` | Journal is durable; package staging may be incomplete. The target has not been intentionally moved. |
| `prepared` | All staged files were written and verified; publication has not been recorded. |
| `old-moved` | During update or uninstall, the prior managed directory was moved to the transaction backup. |
| `publishing` | The publication intent is journaled immediately before the new directory rename. |
| `new-moved` | The verified staged tree was renamed to the managed target. |
| `receipt-published` | Receipt publication/removal completed; the journal still requires commit. |
| `committed` | Operation is durable; recovery only removes remaining transaction scratch. |

Before `committed`, recovery uses the journal, receipt and observed tree hashes to roll back. If any target or backup cannot be proven safe, recovery preserves it and reports a fatal diagnostic instead of deleting unknown data. The transaction directory is cleaned without following reparse points. A process interruption after the new tree is published is covered by the restart recovery path.

The current implementation relies on staging and targets being on the same filesystem so directory rename is atomic. The Workspace `.ntl` and `mods` directories must be plain directories, not reparse points. A persistent lock file remains under `.ntl/installer`; the OS share lock, not file existence, indicates an active operation. File contents are flushed before rename, and process interruption is covered by tests; power-loss durability of directory metadata and renames has not been verified.

## Read-only coexistence analysis

`NtlmodWorkspaceCoexistenceAnalyzer` accepts validated `NtlmodWorkspaceMod` values and optionally an in-memory `NtlmodWorkspaceResourceIndex`. It reports duplicate Mod identities, resource path and case conflicts, missing declared resources, manifest conflicts, dependency resolution findings, and explicit priority comparisons. Results have deterministic ordering. Priority values are input-only and are never persisted. A higher numeric priority is reported as a potential precedence suggestion; it is not an approved winner or write authorization.

The `--workspace-conflicts <root>` CLI builds an in-memory index and reports these diagnostics as JSON. It does not write the Workspace or a cache.

## Current limits

- Receipts and journals are local metadata, not signed trust records. A party able to rewrite both installed files and receipts is outside this integrity check's protection boundary.
- The current implementation refuses downgrade and same-version byte replacement; any different policy needs an explicit future decision.
- No game directory, save, `data.win`, or user Mods are read or modified by the installer.
- The implementation and tests are Windows-hosted in this task. No non-Windows exclusivity or reparse behavior is claimed.
- No persistent load order, automatic conflict resolution, publisher identity, signature verification, or cross-Workspace deployment is defined here.
