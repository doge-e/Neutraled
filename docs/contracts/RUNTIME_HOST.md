# Detached Runtime host

P3-R9 implements the isolated slice of Tasks 151–156, 161–164 and 168 inside Neutraled.Builder. Registration, capability policy and delivery order are Proposed. This host never boots the game, guesses a chapter or loads executable code from an archive.

## Using the host

1. Pack and install each Mod through the Workspace services. Create a single-use `RuntimeHost` with an explicit local Workspace and a per-read limit. The default limit is 4 MiB and the maximum is 64 MiB.
2. Call `Register` once per managed Mod with its exact identity and version, required host API range, requested capabilities, optional trusted module and explicit LanguageUnit bindings. Independently supply the application's allowed capabilities. Only the intersection is granted. The default grant is empty. Register trusted adapter factories before initialization.
3. Call `Initialize` and then `Activate`. Check the result, successful and faulted module counts, `Query()` and `Diagnostics`. Both transitions verify an installation snapshot before calling modules. A storage-only installation, incomplete registration set, pending transaction, unresolved dependency, incompatible environment or unverified receipt blocks startup. Every required dependency must start before its consumers.
4. Use the module's own `RuntimeModContext` to query or read declared resources, request a validated unit, execute through a registered adapter or subscribe to events. Reads verify the declared type, normalized relative location, size and digest against installation evidence. Resources cannot be written through this API.
5. Deactivate consumers before their dependencies. `Stop` shuts down in reverse order, revokes subscriptions and closes adapters. Dispose the host and start a new session to reload a changed installation. Stopped and faulted contexts cannot regain their grants.

The lifecycle follows Created → Initializing → Initialized → Active → Stopping → Stopped. A fatal failure during startup faults the host and triggers cleanup. A module failure isolates its dependents while allowing independent healthy modules to run. A caller receiving RT-BUSY should retry after the conflicting synchronous operation returns. No application callback runs while the loader holds its Workspace lease.

## Version and language boundaries

`RuntimeApi.Current` uses the existing Builder API version and the NTLMOD SemVer range evaluator. Product compatibility, game API major checks, Manifest schema, Mod version, LanguageUnit schema and IR version have independent checks. An application binds the API range and LanguageUnit paths to an exact Mod registration in memory. Unknown Manifest fields remain opaque. Game requirements cannot be satisfied by an unbound session.

The loader uses LanguageUnitJson, SourceFingerprint, the NLS frontend registry and canonical IR validation. It limits each unit to 128 KiB, each companion to 2 MiB and the session to 2,048 units and 16 MiB of input. Loading a unit does not run it. Tasks 157–160 still own real adapters and game interop. An absent adapter produces an explicit failure. The existing GML bootstrap and live interpreter keep their own entry points.

## Events and trust boundary

The host publishes typed Pulse and Notification values synchronously in registration order. A dispatch snapshots subscribers. Additions take effect next time and cancellation skips pending callbacks. The service rejects duplicate subscriptions, recursive publication and more than 1,024 subscriptions. Handler exceptions become per-Mod diagnostics. The host retains at most 256 diagnostics and never records raw exception text.

The application trusts the in-process module and adapter implementations. Capability checks restrict calls through this API. They cannot sandbox arbitrary native or managed code, prevent a callback from blocking or authenticate a publisher. Runtime Bridge, NAR and the in-game lifecycle remain separate work.

Run `tools/runtime-host-test.ps1` on the Windows development host. It exercises real temporary packages and installations. Timings describe the isolated session only.
