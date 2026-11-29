# Neutraled CLI reference (auto-generated)

> This file is generated from `builder/CliCatalogDetails.cs` by `ntl-gui.exe --gen-docs`; **do not edit by hand**.
> To change a switch description, edit `CliCatalogDetails.cs` and regenerate; `--gen-docs --check` detects stale output.

Common entry points: `--deploy` / `--deploy-all` / `--launch root|chapterN|all` / `--help` / `--verify` / `--doctor` / `--deploy-state` / `--restore-session`.

| switch | description | takes value | level | category |
| --- | --- | --- | --- | --- |
| `--asset-guard` | warn when layer code references missing resource names | yes | dev | Assets & forensics |
| `--adopt-current` | adopt the current original files as the new baseline |  | advanced | Vanilla backup |
| `--backup-status` | read-only summary of the four backup layers and rebuildable cache |  | advanced | Vanilla backup |
| `--baseline` | unified entry for vanilla backup verify/repair/restore/status | yes | advanced | Vanilla backup |
| `--from` | backup repair source, or source profile to copy | yes | dev | Vanilla backup |
| `--repair-backup` | repair original backups from a trusted source |  | common | Vanilla backup |
| `--restore-chapter` | restore live chapter files to original |  | common | Vanilla backup |
| `--restore-session` | restore using the last launch deploy session |  | common | Vanilla backup |
| `--update-check` | check read-only whether the game updated |  | common | Vanilla backup |
| `--verify-backup` | verify original backups read-only |  | common | Vanilla backup |
| `--all-slots` | apply to every save slot |  | dev | B-side |
| `--bside-list` | list the B-side state of every save slot |  | advanced | B-side |
| `--flag915` | set the B-side progress flag[915] directly | yes | dev | B-side |
| `--from-slot` | copy from this slot before rewriting | yes | dev | B-side |
| `--make-bside` | rewrite an existing save into B-side state (flag[915]/[916]) |  | advanced | B-side |
| `--phase` | B-side phase (same as --flag915, e.g. 1/20) | yes | dev | B-side |
| `--slot` | select the save slot | yes | advanced | B-side |
| `--cache-applied` | show which cache entry is applied to live |  | dev | Cache |
| `--cache-check` | preview whether the cache hits for the given target |  | advanced | Cache |
| `--cache-clear` | clear the deploy cache |  | advanced | Cache |
| `--cache-dedup` | merge duplicate cache entries |  | dev | Cache |
| `--cache-list` | list cache entries and their sizes |  | advanced | Cache |
| `--cache-max` | set the cache size limit in MB for launch | yes | dev | Cache |
| `--cache-max-set` | write the cache size limit in MB to config.json only (no deploy, no launch) | yes | advanced | Cache |
| `--no-cache` | disable reading the deploy cache |  | advanced | Cache |
| `--chapter` | select the target chapter | yes | common | Chapters |
| `--fork` | copy an installed chapter as the base | yes | dev | Chapters |
| `--mode` | set the creation mode for a new chapter | yes | advanced | Chapters |
| `--new-chapter` | scaffold a runnable custom chapter | yes | advanced | Chapters |
| `--template` | choose the new chapter template | yes | dev | Chapters |
| `--audit-inputscan` | audit input scan results against the old logic | yes | dev | Debug & development |
| `--fast-deploy` | fast deploy (skips input redirection; trade-off: in-chapter console input isolation stops working) |  | dev | Debug & development |
| `--full-deploy` | force the full deploy path |  | dev | Debug & development |
| `--gml-check` | compile-check layer GML with deploy rules |  | dev | Debug & development |
| `--ignore-unknown` | ignore unknown switch validation |  | dev | Debug & development |
| `--merge-selftest` | run the three-way merge self-test |  | dev | Debug & development |
| `--no-launch` | do not launch the game during self-test |  | dev | Debug & development |
| `--no-save-rename` | disable save renaming during deploy |  | dev | Debug & development |
| `--no-timelines` | skip timeline deploys for parallel workers |  | dev | Debug & development |
| `--no-update-check` | skip the game update check |  | dev | Debug & development |
| `--probe-code` | inspect object code at instruction level | yes | dev | Debug & development |
| `--probe-object` | inspect object headers and event tables | yes | dev | Debug & development |
| `--probe-selftest` | self-test the code probe tools |  | dev | Debug & development |
| `--probe-timeline-runtime` | precheck timeline runtime files without writing |  | dev | Debug & development |
| `--self-check` | force a self-check of the output after deploy |  | dev | Debug & development |
| `--selftest` | run the end-to-end self-test |  | advanced | Debug & development |
| `--send-f2` | send F2 during the focus test |  | dev | Debug & development |
| `--send-keys` | send a key sequence during the focus test | yes | dev | Debug & development |
| `--send-text` | send text during the focus test | yes | dev | Debug & development |
| `--verify-refcopy` | verify that cross-pool copies stay faithful | yes | dev | Debug & development |
| `--accept-base-drift` | continue deploying even if the base mod data.win does not match the game build |  | dev | Deploying |
| `--base-mod` | choose the whole-package mod used as deploy base |  | advanced | Deploying |
| `--deploy` | deploy root or the chosen chapter |  | common | Deploying |
| `--deploy-all` | deploy every target in parallel |  | common | Deploying |
| `--force-timelines` | force redeploy of timeline outputs |  | dev | Deploying |
| `--jobs` | set the number of parallel deploy workers | yes | dev | Deploying |
| `--no-root` | deploy only the chosen chapter without root |  | advanced | Deploying |
| `--export-packs` | export resource packs that can be layered | yes | advanced | Exporting assets |
| `--export-shaders` | export shader resources used for color grading | yes | dev | Exporting assets |
| `--map-out` | set the output directory for maps or assets | yes | dev | Exporting assets |
| `--add-external` | register a standalone exe as an external chapter | yes | advanced | External chapters |
| `--ensure-watcher` | start the watcher silently if it is not running |  | advanced | External chapters |
| `--ext-args` | extra arguments passed to the external engine | yes | dev | External chapters |
| `--focus-test` | test whether a background process can grab game focus | yes | dev | External chapters |
| `--keep` | keep the game process after the focus test |  | dev | External chapters |
| `--watch-autostart` | manage watcher autostart |  | advanced | External chapters |
| `--watch-external` | run the silent watcher for external engines |  | advanced | External chapters |
| `--chars` | set the explicit character list for the font | yes | dev | Fonts |
| `--charset` | choose the character set used to build the CJK font | yes | dev | Fonts |
| `--font-name` | set the resource name of the generated font | yes | dev | Fonts |
| `--font-native` | merge local glyphs into the font package |  | advanced | Fonts |
| `--font-probe` | show glyph counts for fonts in a data.win |  | advanced | Fonts |
| `--font-source` | choose the local glyph source | yes | dev | Fonts |
| `--from-font` | copy glyphs from an existing data.win | yes | dev | Fonts |
| `--make-cjk-font` | build a CJK font package |  | advanced | Fonts |
| `--size` | font pixel size for CJK builds, or queue entry byte size | yes | dev | Fonts |
| `--source-font` | set the source font when copying glyphs | yes | dev | Fonts |
| `--ttf` | set the ttf used to build the font | yes | dev | Fonts |
| `--as-delta` | force xdelta import (preserves the old --fetch behavior) |  | dev | GameBanana |
| `--fetch` | legacy alias (deprecated): use --install-id | yes | dev | GameBanana |
| `--fetch-mod` | legacy alias (deprecated): use --install-id (picks the largest file by default) | yes | advanced | GameBanana |
| `--file` | 1-based file index (--install-id / --gb-install) |  | dev | GameBanana |
| `--gb-files` | list files of a GameBanana entry |  | advanced | GameBanana |
| `--gb-install` | legacy alias (deprecated): use --install-id |  | advanced | GameBanana |
| `--gb-search` | legacy alias (deprecated): use --search |  | advanced | GameBanana |
| `--gb-type` | set the GameBanana entry type | yes | dev | GameBanana |
| `--install-id` | unified entry: download a GameBanana entry and route it to the right importer | yes | common | GameBanana |
| `--install-url` | unified entry: download from a direct URL and route it to the right importer | yes | advanced | GameBanana |
| `--model` | set the GameBanana model to Mod or Wip | yes | dev | GameBanana |
| `--no-blocklist` | do not filter the GameBanana blocklist when searching |  | advanced | GameBanana |
| `--per-page` | search results per page (1..100, default 15) | yes | advanced | GameBanana |
| `--route-probe` | read-only probe of a local package with an importer recommendation | yes | advanced | GameBanana |
| `--search` | unified search entry (blocklist on by default; --dry-run uses no network) | yes | advanced | GameBanana |
| `--as` | force the package kind (xdelta|datawin|ntlmod|kristal|gm3p|external) | yes | dev | Importing mods |
| `--base` | set the baseline data.win for layers or packs | yes | dev | Importing mods |
| `--diff-override` | let later layers win when diff layers conflict |  | dev | Importing mods |
| `--diff-verbose` | print verbose diff layer processing logs |  | dev | Importing mods |
| `--extract-diff` | extract a whole-package mod into a diff layer | yes | advanced | Importing mods |
| `--import-all` | import every target in parallel |  | advanced | Importing mods |
| `--import-delta` | import an xdelta or modified data.win | yes | advanced | Importing mods |
| `--import-mod` | import a mod package with auto format detection | yes | common | Importing mods |
| `--layer-from-base` | build a source-level diff layer by decompiling | yes | dev | Importing mods |
| `--no-timeline` | skip timeline generation when importing |  | dev | Importing mods |
| `--convert-kristal` | convert a Kristal mod into Neutraled format | yes | advanced | Kristal |
| `--import-kristal` | import a Kristal project or mod | yes | advanced | Kristal |
| `--import-kristal-map` | import a Tiled map from Kristal | yes | dev | Kristal |
| `--kristal-console` | inject the console into a fused Kristal exe |  | advanced | Kristal |
| `--kristal-console-restore` | restore a fused exe from its backup |  | dev | Kristal |
| `--kristal-ensure` | inject only when the console is missing or stale |  | dev | Kristal |
| `--kristal-merge` | merge plugins into a Kristal host project | yes | dev | Kristal |
| `--map-id` | set the id of the imported map | yes | dev | Kristal |
| `--validate-kristal` | validate a Kristal mod | yes | dev | Kristal |
| `--with` | set plugin directories to merge into the host | yes | dev | Kristal |
| `--lang` | set the output language | yes | common | Language |
| `--lang-coverage` | report language pack coverage |  | advanced | Language |
| `--lang-list` | list available interface languages |  | advanced | Language |
| `--lang-migrate` | merge legacy gui_lang.txt into config.json lang and archive it |  | advanced | Language |
| `--lang-resolve` | show where the language comes from (--lang, NTL_LANG, config, default) |  | advanced | Language |
| `--lang-template` | export a translation template |  | dev | Language |
| `--lang-use` | switch the interface language and save it |  | advanced | Language |
| `--author` | set the author name for a mod or chapter | yes | advanced | Mod management |
| `--conflicts` | only check mod conflicts without deploying |  | common | Mod management |
| `--mod-force` | continue even if a checksum does not match |  | dev | Mod management |
| `--mod-install` | install a native Neutraled or Kristal mod package | yes | advanced | Mod management |
| `--mod-list` | list installed mods (--json for machine-readable output) |  | common | Mod management |
| `--name` | override the mod or package name | yes | advanced | Mod management |
| `--new-mod` | scaffold a new mod | yes | common | Mod management |
| `--pack` | pack a mod into an ntlmod file | yes | advanced | Mod management |
| `--frontend-matrix` | capability matrix for CLI/GUI/Studio/Web |  | advanced | Platform |
| `--platform-info` | show platform capabilities and writability |  | advanced | Platform |
| `--plugin-disable` | disable a plugin |  | advanced | Plugins |
| `--plugin-enable` | enable a plugin |  | advanced | Plugins |
| `--plugin-hooks` | list hooks registered by plugins |  | dev | Plugins |
| `--plugin-info` | show details of a plugin |  | dev | Plugins |
| `--plugin-install` | install a plugin |  | advanced | Plugins |
| `--plugin-list` | list plugins |  | advanced | Plugins |
| `--plugin-remove` | remove a plugin |  | advanced | Plugins |
| `--desc` | set the description of a profile |  | dev | Profiles |
| `--profile-copy` | copy a profile |  | dev | Profiles |
| `--profile-delete` | delete a profile |  | dev | Profiles |
| `--profile-export` | export a profile |  | dev | Profiles |
| `--profile-import` | import a profile |  | dev | Profiles |
| `--profile-list` | list profiles (--json for machine-readable output) |  | advanced | Profiles |
| `--profile-new` | create a profile |  | advanced | Profiles |
| `--profile-rename` | rename a profile |  | dev | Profiles |
| `--profile-show` | show the contents of a profile |  | advanced | Profiles |
| `--profile-use` | apply a profile |  | advanced | Profiles |
| `--delete-after` | delete the download after a queue item installs |  | dev | Download queue |
| `--delete-file` | also delete the downloaded file when removing a queue item |  | dev | Download queue |
| `--no-install` | download only without installing for queue runs |  | dev | Download queue |
| `--queue-add` | add a download to the queue |  | advanced | Download queue |
| `--queue-list` | list the download queue |  | advanced | Download queue |
| `--queue-remove` | remove an entry from the queue |  | dev | Download queue |
| `--queue-run` | run the download queue |  | advanced | Download queue |
| `--url` | set the download url of a queue entry |  | dev | Download queue |
| `--no-backup` | store only the manifest when creating a restore point |  | dev | Restore points |
| `--profile` | choose the source profile for a restore point |  | dev | Restore points |
| `--restore-apply` | apply a whole-game restore point |  | advanced | Restore points |
| `--restore-create` | create a whole-game restore point |  | advanced | Restore points |
| `--restore-delete` | delete a restore point |  | dev | Restore points |
| `--restore-export` | export a restore point file |  | dev | Restore points |
| `--restore-import` | import a restore point file |  | dev | Restore points |
| `--restore-list` | list restore points |  | advanced | Restore points |
| `--link-saves` | link the save directory | yes | advanced | Saves |
| `--repair-saves` | repair dangling save links |  | advanced | Saves |
| `--restore-save` | restore a save slot from backup |  | advanced | Saves |
| `--save-list` | list save slots |  | advanced | Saves |
| `--block-add` | add an entry to the GameBanana blacklist |  | dev | Safety & blocking |
| `--block-list` | list the GameBanana blacklist |  | dev | Safety & blocking |
| `--block-remove` | remove an entry from the GameBanana blacklist |  | dev | Safety & blocking |
| `--kind` | set the blacklist entry match kind |  | dev | Safety & blocking |
| `--snapshot-auto` | snapshot every mod as a fallback |  | dev | Snapshots |
| `--snapshot-create` | snapshot the current mod content |  | advanced | Snapshots |
| `--snapshot-delete` | delete a version snapshot |  | dev | Snapshots |
| `--snapshot-import` | import a snapshot |  | dev | Snapshots |
| `--snapshot-list` | list version snapshots of a mod |  | advanced | Snapshots |
| `--snapshot-use` | switch to a snapshot |  | advanced | Snapshots |
| `--force` | force redo even when caches or outputs exist |  | common | Getting started |
| `--game` | set the game root directory | yes | advanced | Getting started |
| `--help` | show help |  | common | Getting started |
| `--install` | install Neutraled into the game directory |  | common | Getting started |
| `--launch` | deploy then launch the game through Steam (bare --launch = root; optional chapter) |  | common | Getting started |
| `--no-start` | deploy only, do not launch Steam (pair with --launch; used by Studio/automation) |  | advanced | Getting started |
| `--src` | set the install source directory | yes | dev | Getting started |
| `--uninstall` | uninstall Neutraled from the game directory |  | common | Getting started |
| `--version` | show the builder version |  | common | Getting started |
| `--yes` | answer yes to confirmation prompts |  | common | Getting started |
| `--theme-import` | import a theme |  | dev | Themes |
| `--theme-list` | list themes |  | advanced | Themes |
| `--theme-show` | show the contents of a theme |  | dev | Themes |
| `--theme-use` | apply a theme |  | advanced | Themes |
| `--api-doc` | generate the API reference docs |  | dev | Tools |
| `--check` | check whether generated docs are stale without writing |  | dev | Tools |
| `--config-get` | show the effective value and source of one config key | yes | advanced | Tools |
| `--config-keys` | list all config.json keys (type, owner, default, deprecated) |  | advanced | Tools |
| `--config-migrate` | migrate deprecated config keys to canonical ones (old keys kept) |  | advanced | Tools |
| `--config-set` | read-modify-write a single key in config.json | yes | advanced | Tools |
| `--dry-run` | analyze only without writing anything |  | advanced | Tools |
| `--dump` | dump the decompiled code for one entry | yes | dev | Tools |
| `--dumpall` | dump every code entry | yes | dev | Tools |
| `--extract` | extract zip, 7z, rar and other archives | yes | dev | Tools |
| `--find` | find code that references a symbol | yes | dev | Tools |
| `--gameinfo` | show game version and chapter information |  | dev | Tools |
| `--gen-docs` | generate the CLI reference documentation |  | dev | Tools |
| `--json` | print machine-readable JSON output |  | advanced | Tools |
| `--list` | list matching code entries | yes | dev | Tools |
| `--listobjs` | list object resources | yes | dev | Tools |
| `--listrooms` | list room resources |  | dev | Tools |
| `--listsprites` | list sprite resources | yes | dev | Tools |
| `--make-icon` | generate the application icon |  | dev | Tools |
| `--note` | add a note to a snapshot or blacklist entry |  | dev | Tools |
| `--out` | set the output file or directory | yes | advanced | Tools |
| `--room` | filter rooms by name | yes | dev | Tools |
| `--sprite` | show details of a sprite | yes | dev | Tools |
| `--content-check` | check that output fonts cover all displayed text |  | advanced | Verify & self-check |
| `--deploy-state` | report whether live is original or deployed |  | common | Verify & self-check |
| `--doctor` | run environment and dependency self-checks |  | common | Verify & self-check |
| `--info` | show a summary of a data.win |  | common | Verify & self-check |
| `--lint` | run static rule checks |  | common | Verify & self-check |
| `--smoke` | run the API smoke test |  | common | Verify & self-check |
| `--verify` | verify the injected result |  | common | Verify & self-check |
| `--auto-stop` | stop the web UI automatically when idle |  | dev | Web UI |
| `--no-open` | do not open a browser when starting the web UI |  | dev | Web UI |
| `--web` | start the local web interface |  | advanced | Web UI |
