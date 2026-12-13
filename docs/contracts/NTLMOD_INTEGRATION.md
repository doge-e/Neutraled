# NTLMOD and Workspace operations

P3-R9 integration notes. Physical layout, compatibility policies, activation decisions and coordination rules remain Proposed. All examples use the existing GUI executable in CLI mode. Run commands separately and supply explicit local paths. The output is JSON with diagnostics. Exit 0 means clean completion, 2 means usable with diagnostics, 3 means invalid input or blocked operation and 4 means an internal failure.

## Package and installation lifecycle

```text
ntl-gui --workspace-create work --name Example
ntl-gui --ntlmod-manifest src/ntlmod.json
ntl-gui --ntlmod-pack src --out first.ntlmod
ntl-gui --ntlmod-check first.ntlmod
ntl-gui --ntlmod-integrity first.ntlmod
ntl-gui --ntlmod-extract first.ntlmod --out unpacked
ntl-gui --workspace-install-check work --workspace-package first.ntlmod
ntl-gui --workspace-install work --workspace-package first.ntlmod
ntl-gui --workspace-installed work --mod-id example
ntl-gui --workspace-install-check work --workspace-package next.ntlmod --mod-id example
ntl-gui --workspace-update work --workspace-package next.ntlmod --mod-id example
ntl-gui --workspace-recover work
ntl-gui --workspace-uninstall work --mod-id example
ntl-gui --workspace-validate work
```

The second package must declare the same Mod and a higher SemVer for a content change. The installer refuses adoption, downgrade and same-version replacements. Query and check commands never run recovery. Look at Changed and Recovered separately, including on errors after commit. See [transaction evidence](NTLMOD_INSTALLER.md) before resolving ambiguous recovery material.

The check command uses a verified package inventory in place of the updated directory. Current, projected, introduced and resolved findings are snapshots. A successful storage check can still report CanActivate=false. The activation prerequisite includes complete receipt coverage, dependency resolution and coexistence diagnostics. A blocked state has no usable load order. DependencyFirstOrder returns dependencies before consumers and preserves the legacy graph traversal API. Runtime registration and capabilities have further [requirements](RUNTIME_HOST.md).

## Legacy boundary

PackageRouter identifies the ntlmod.json marker before legacy deployment overrides. ModInstall, ModdingImport and legacy discovery exclude Workspace packages. Only an explicit Workspace install consumes the new package. Unchanged legacy inputs continue through their existing routes.

```text
ntl-gui --ntlmod-migrate original.ntlmod
ntl-gui --ntlmod-migrate original.ntlmod --out candidate.json
ntl-gui --ntlmod-convert original.ntlmod --out converted.ntlmod
```

Migration without an output is read-only. Conversion requires a lossless eligible Task141 plan, an unchanged source, bounded and verified payloads, a new destination, successful Pack and matching reopened per-file digests. Unmapped fields or ambiguous behavior require review. Conversion never deploys content or updates the original.

## Ownership and lifetime

Each participating synchronous operation takes a nonblocking named Workspace mutex keyed by the normalized local path. Only nested reads are allowed. Installer mutations then take the existing exclusive file lock. The OS releases both on process exit. No new lock file is created by a reader. This protocol targets cooperating clients on one machine. Avoid alternate network aliases and concurrent writes outside the protocol.

A Resource Manager index is a point-in-time view. Call Refresh to rescan after another client writes. LoadOrRebuild may publish a derived cache under a write lease. Read-only commands use memory. Editing a managed Mod requires a separate authoring copy. Resource edits never repair receipts. Pack, extract, migration and nested Workspace writes cannot target the protected metadata or Mod trees.

ProjectDataProbe checks explicitly configured paths only. It records readable nonempty data sources independently of configuration validity. NlsCandidatePreparation checks a source identity, digest and writeback plan and creates a detached temporary preview. It provides no game writeback operation.

Run the production-cli, installer-security, p3-closure and ntlmod-e2e test scripts under tools for independent processes, interruption and recovery, cross-component coordination, resource projection and lifecycle checks.
