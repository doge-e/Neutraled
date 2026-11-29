# GameBanana: Search, One-Click Install and Download Queue

> In one sentence: this page covers "finding DELTARUNE mods on GameBanana without opening a browser, downloading them, queueing them up, and keeping the things you do not want out of the search results".
>
> This page is a deep dive into §5/§6 of [MANAGE.md](MANAGE.md): it covers only the three areas of GameBanana, the download queue and the blacklist; for how to import what has been downloaded and the format-conversion rules of the import, see [PIPELINE.md](PIPELINE.md); for deployment and caching see [PIPELINE.md](PIPELINE.md).
>
> **Entry-point names (since 2026-10)**: the standard entry points are `--search` / `--install-id` / `--install-url` / `--route-probe`; the old names `--gb-search`, `--gb-install`, `--fetch` and `--fetch-mod` still work but print one `[deprecated]` line. The old and the new names now share the same implementation, so the "old-name era" output excerpts below are for historical reference only; the behavioral differences are noted in §3.

## Purpose

The GameBanana-related features in the builder are four switch families plus one blacklist:

| Switch family | What it does |
|---|---|
| `--search` / `--gb-files` / `--install-id` | Search, view the file table, download and import (the old names `--gb-search` / `--gb-install` are working aliases) |
| `--queue-add` / `--queue-list` / `--queue-run` / `--queue-remove` | Download queue (queue first, download everything at once later) |
| `--block-list` / `--block-add` / `--block-remove` | Blacklist (filters the search-result list only) |
| `--install-url <url>` / `--route-probe <path>` | Direct-link download and import, read-only probing of the local package type (the old names `--fetch` / `--fetch-mod` have been merged into `--install-id`) |

On GameBanana **DELTARUNE's game id is 6755** (written in the source as `GameBanana.DeltaruneGameId = 6755`), and every search carries `_idGameRow=6755`, so results from other games cannot show up. Note that Kristal is **a separate game entry (id 16251)** and is not under 6755; see [PIPELINE.md](PIPELINE.md).

Every command-line example in this page was really run (2026-09-26, this machine: Windows 10.0.19045 + .NET 9.0.20), and the output is pasted verbatim (Chinese output from the original capture is rendered in English below). `$exe` in the commands refers to:

```powershell
$exe = "E:\steam\steamapps\common\DELTARUNE\Neutraled\gui\bin\Release\net9.0-windows\ntl-gui.exe"
```

**Every GameBanana / queue / theme / language command first prints a two-line common prefix**, which is not repeated below. When these outputs were captured, `lang` in `Neutraled/config.json` was `zh`, so the original capture is in Chinese (rendered in English below); this field also decides the builder's own printing language (setting it to `ru` turns even the builder's output into Russian; see [THEMES-LANGS.md](THEMES-LANGS.md)):

```text
Game root: E:\steam\steamapps\common\DELTARUNE
[lang] loaded 7 external language packs: de, es, fr, ja, ko, ru, zh-tw (15715 translations in total)
```

## 1. Search: `--search`

```powershell
& $exe --search kris
# the old name works too: & $exe --gb-search kris (prints an extra [deprecated] line)
```

```text
[GB] search "kris" (per page 15 entries)
[GB] # | id | name | author | downloads | updated
[GB] 1 | 705025 | Kris over Kris THE Rory Jr. demo | Pavliggg | 0 | 
[GB] 2 | 452441 | NES Mario Over Kris Mod | TopTextBottomText | 0 | 
[GB] 3 | 601887 | Deltarune Chara Mod | des413 | 0 | 
…
[GB] 13 | 250818 | Frisk | DazzlingNikki | 0 | 
[GB] 13 results in total
```

- The new entry point `--search` consumes only **one** token immediately after it; quote multi-word queries: `--search "kris over kris"`. The old name `--gb-search` still joins several trailing tokens into one keyword (historical behavior).
- `--per-page N` is only a parameter **passed through** to the API; **the number of returned entries is decided by GameBanana**. Measured: `--search "kris over kris" --per-page 3` prints "per page 3 entries" in the table header, yet still returns 13 entries.
- `--no-blocklist` turns blacklist filtering off; `--dry-run` is zero-network (prints the plan only, `network=false` in `--json`).
- With no results it prints one line, "[GB] no search results"; when the search fails it prints "[GB] search failed: …" and returns 1.
- In the table the **download-count column is always 0 and the updated-time column is empty**: this search endpoint's response carries no values for these two fields; it is not a network problem on your side.

## 2. File Table: `--gb-files`

```powershell
& $exe --gb-files 705025
```

```text
[GB] mod 705025 (type Mod), 2 files in total
[GB] # | file id | file name | size | notes
[GB] 1 | 1786099 | krisoverkrisc1.zip | 519 KB | THE ultimate
[GB] 2 | 1815820 | rorydemo.zip | 810 KB | demo with no Kris
```

`--gb-type` defaults to `Mod` and specifies the entry type (`Mod` / `Wip` / …). It is **not listed in `--help`** but is accepted by the implementation:

```powershell
& $exe --gb-files 705025 --gb-type Wip
# → exit code 1
# [GB] failed to fetch the file table: Response status code does not indicate success: 404 (Not Found).

& $exe --gb-files 705025 --gb-type NoSuchType
# → exit code 1
# [GB] failed to fetch the file table: 'W' is an invalid start of a value. LineNumber: 1 | BytePositionInLine: 0.
```

The second line looks baffling, but what actually happened is that the API returned **non-JSON text** for the unknown type and the parser reported that sentence. Type names allow letters only and are at most 16 characters long (see §3).

## 3. One-Click Install: `--install-id`

```powershell
& $exe --install-id <modId> [--file N] [--as KIND] [--as-delta] [--dry-run] [--json]
& $exe --install-url <url> [--as KIND] [--dry-run] [--json]
```

The flow is: fetch the file table → select one file → download to `Neutraled/dl/` → `PackageRouter` probes the package type (xdelta / data.win / .ntlmod / Kristal / GM3P / external engine) → route it to the matching importer. **`--file` is now a 1-based index (not the old "file id")**; when it is not given, `--install-id` takes the first file, while the old name `--fetch-mod` keeps the historical "take the largest file" behavior. **The command line now imports automatically** (the old claim of "download only, no import, exit code 2" is obsolete; see the note in §3 below).

`--dry-run` is zero-network: it only outputs the "probe → download → import" plan, and `--json` is pure JSON (`schemaVersion=1`).

Historical error paths (outputs from the old-name era; the commands still work, but this section is authoritative for the argument semantics):

```powershell
& $exe --gb-install 705025 --file 999999
# → exit code 3
# [GB] one-click install: mod 705025 (type Mod)
# [GB] the file table of mod 705025 has no file id 999999
# [GB] available file ids: 1786099, 1815820

& $exe --gb-install 705025 --file 0
# → exit code 3
# [GB] invalid file id: 0

& $exe --gb-install 705025 --gb-type ../etc
# → exit code 3
# [GB] invalid type name: ../etc (letters only, at most 16 characters)

& $exe --gb-install 999999999
# → exit code 1
# [GB] install failed: Response status code does not indicate success: 404 (Not Found).
```

A real download (this one was really run; the network download completed):

```powershell
& $exe --gb-install 705025 --file 1786099
```

```text
[GB] one-click install: mod 705025 (type Mod)
[GB] selected file: krisoverkrisc1.zip (id 1786099, 519 KB)
[download] starting download: 705025-1786099-krisoverkrisc1.zip
[download] 17% (92/519 KB)
[download] 79% (412/519 KB)
    curl attempt 1: 519 KB / 519 KB
[download] 100% (519/519 KB)
[download] done: 705025-1786099-krisoverkrisc1.zip (519 KB)
[GB] no importer injected (ImportHook); the file was downloaded but not installed: E:\steam\steamapps\common\DELTARUNE\Neutraled\dl\705025-1786099-krisoverkrisc1.zip
[GB] assign GbBrowse.ImportHook in Program.cs at startup, or import the file above by hand
```

**The command line imports automatically (since 2026-10)**: `--install-id` / `--install-url` and the old names `--fetch` / `--fetch-mod` / `--gb-install` all go through the same `builder/InstallFlow.cs` (probe → download → import) and no longer stop at "downloaded but not installed". The "importer not injected" excerpt above is historical output from an old version, kept for comparison.

Note that `--queue-run` still has "download the queue only" semantics (queue entries are accumulated by the web panel or by `--install-*`); when you need an import, use `--install-*` or the web panel.

### Exit Codes

| Code | Meaning |
|---|---|
| 0 | Success (in a batch install: at least one succeeded and none failed) |
| 1 | Network or IO failure (including 404); on an import failure it **passes through the importer's own return code** |
| 2 | The file was downloaded but no importer was injected, so it cannot be installed automatically |
| 3 | Invalid argument (file id ≤ 0, invalid type name, the specified file does not exist) |

## 4. Blacklist: `--block-*`

The blacklist lives in `Neutraled/blacklist.json` (measured: the initial content is a single empty-table line):

```json
{"entries": []}
```

There are three `kind` values, each matching differently:

| kind | Matches against | How it matches |
|---|---|---|
| `id` | the entry's mod id | **exact** equality |
| `name` | the entry name | case-insensitive **substring** |
| `category` | the entry type (Mod / Wip / …) | case-insensitive **substring** |

```powershell
& $exe --block-add 999001 --kind id --note docs smoke test
# [blacklist] added 999001

& $exe --block-list
# [blacklist] file: E:\steam\steamapps\common\DELTARUNE\Neutraled\blacklist.json
# [blacklist] 1 entry in total
# [blacklist] kind=id  value=999001  note=docs smoke test  added=2026-09-26 12:32:56
```

**Measured filtering effect**: after adding `Kris over Kris` to the blacklist by name and searching the same term again, 13 entries become 12 and one extra filtering-count line appears:

```text
[GB] blacklist filtered out 1 entry
[GB] 2 | 452441 | NES Mario Over Kris Mod | TopTextBottomText | 0 | 
```

Then blacklist the whole `Mod` type and the same search goes empty:

```text
[GB] blacklist filtered out 13 entries
[GB] no search results
```

**Removal must use the same kind**, otherwise nothing is removed (measured):

```powershell
& $exe --block-remove "Kris over Kris"
# → exit code 1
# [blacklist] Kris over Kris not found

& $exe --block-remove "Kris over Kris" --kind name
# → exit code 0
# [blacklist] removed Kris over Kris

& $exe --block-remove Mod --kind bogus
# → exit code 1
# [blacklist] unknown kind: bogus (available: id/name/category)
```

Two pitfalls measured in practice:

- **Adding a duplicate still returns 0**: it first prints "[blacklist] 999001 already exists" and then still prints "[blacklist] added 999001", with exit code 0. To tell whether it was really added, look at the first line.
- **The blacklist filters the search list only**. In the source, filtering happens in exactly two places: the results of `--search` (including the old name `--gb-search`) and the search results of the web interface. `--gb-files` and `--install-id` given a mod id directly (including the old names `--gb-install` / `--fetch-mod`) are **not affected by the blacklist** — the blacklist means "do not show it to me again", not "forbid installing it".
- A broken `blacklist.json` will not crash the program: if it cannot be read it is treated as an empty table and one line "[blacklist] the file is corrupt, ignoring it: …" is printed. The file also accepts trailing commas and `//` comments, so hand-editing does not need to be too careful.

## 5. Download Queue: `--queue-*`

The queue lets you **line things up first and download them all at once later**, which suits picking several mods at a time. The queue file is `Neutraled/dl/queue.json` and the downloads go into `Neutraled/dl/`.

```powershell
& $exe --queue-add 705025 --name "Kris over Kris" --file 1786099
# [queue] enqueued: gb-705025-1786099-20260926123621 (mod 705025, Kris over Kris)
# [queue] enqueued gb-705025-1786099-20260926123621

& $exe --queue-list
# [queue] queue file: E:\steam\steamapps\common\DELTARUNE\Neutraled\dl\queue.json
# [queue] # | id | mod | name | state | file | size | downloaded | notes
# [queue] 1 | gb-705025-1786099-20260926123621 | 705025 | Kris over Kris | queued | krisoverkrisc1.zip | 519 KB | 0 KB | 
# [queue] 1 item in total
```

- The entry id has the form `gb-<modId>-<fileId or 0>-<yyyyMMddHHmmss>`; when `--file` is not given, the fileId part is `0`.
- When `--name` is not given the name defaults to `GameBanana #<modId>`, and the file table is **queried once synchronously** at the same time to resolve fileId/url/size — so being online is recommended when enqueueing too, otherwise the queue holds only a mod id.
- Enqueueing the same file of the same mod again does not add a second entry; it prints "[queue] an identical entry already exists, reusing it: …".
- After a successful enqueue the command line prints one extra line "[queue] enqueued <id>" (handy for scripts to grab the id).

### Running: `--queue-run`

```powershell
& $exe --queue-run
# → exit code 1
# [queue] run started: 1 item
# [queue] processing gb-705025-1786099-20260926123621: mod 705025 (Kris over Kris)
# [queue] starting download: gb-705025-1786099-20260926123621 → 705025-1786099-krisoverkrisc1.zip
# [queue] download done: gb-705025-1786099-20260926123621 (519 KB)
# [queue] failed: gb-705025-1786099-20260926123621 → no importer injected (ImportHook), cannot install automatically
# [queue] run finished: 0 succeeded / 1 failed / 0 skipped
```

`--queue-run`'s return code is **1 whenever the number of failures is > 0**, so scripts can branch on the exit code directly. Download only, do not install (the recommended command-line usage):

```powershell
& $exe --queue-run --no-install
# → exit code 0
# [queue] skipping download (file already present locally): gb-705025-1786099-20260926123621
# [queue] ready, waiting to be installed (automatic install off): gb-705025-1786099-20260926123621
# [queue] run finished: 1 succeeded / 0 failed / 0 skipped
```

- An empty queue just prints "[queue] the queue is empty" and returns 0 (it does not create the `dl` directory).
- `--delete-after` deletes the file only after **a successful install**; on failure it is kept (measured: the file is still there after a failure).
- The file is written to disk immediately after each item is processed, so **after an interruption you can simply run again**; items already downloaded are skipped.
- `--queue-remove <entry id>` removes an entry; `--delete-file` also deletes the downloaded file (only things inside the `dl` directory may be deleted). A nonexistent entry id returns **3**.

### State Machine

Entry states are stored in `queue.json` as plain ASCII values, so that scripts can check them:

`queued` → `downloading` → `downloaded` → `ready-to-install` → `installed`, plus `failed` and `cancelled`.

Measured: on the command line this chain stops at `ready-to-install` and writes the reason into the error column (the "importer not injected" line above).

### queue.json Structure

The root object is `{"items":[…]}` (hand-written files whose root is directly an array are also accepted). Each entry's field names are camelCase:

| Field | Notes |
|---|---|
| `id` | `gb-<modId>-<fileId>-<timestamp>` |
| `modId` / `modName` / `fileId` / `fileName` | Entry and file information |
| `url` | Direct download link; measured as `https://gamebanana.com/dl/1786099` |
| `state` / `error` | State and failure reason |
| `size` / `got` | Expected bytes and already-downloaded bytes (measured 532001) |
| `localPath` | Local file path |
| `kind` | Defaults to `Mod` |
| `added` / `updated` | In the form `2026-09-26T12:33:04` |

A broken queue file does not crash the program: broken JSON prints "[queue] the queue file is corrupt, treating it as an empty queue: … (reason)", and entries with an invalid id, a duplicate id or an invalid mod id are ignored one by one with the reason stated.

## 6. Downloads: curl, Caching and Resume

There is only one download implementation (the queue deliberately reuses the one the search uses instead of keeping a second copy), and the order is fixed:

1. **The file already exists with a matching size → skip directly** (idempotent):
   `[download] already exists with a matching size, skipping download: 705025-1786099-krisoverkrisc1.zip (519 KB)`
2. **On Windows, the system curl is tried first** (on this machine `C:\WINDOWS\system32\curl.exe`, visible via `--platform-info`). The arguments are
   `curl.exe -s -L -m 900 -C - -A "Mozilla/5.0 (Windows NT 10.0; Win64; x64)" -e "https://gamebanana.com/" -o <file> <url>`,
   where **`-C -` is exactly the resume**, with at most 4 retries and a 1.5 second wait between attempts.
3. If curl is unavailable or fails, it falls back to the built-in HTTP download (one progress line per 10%; **no resume support**).

**Resume measured**: truncate a downloaded 532001-byte file to 200000 bytes and run the same command again:

```text
[download] starting download: 705025-1786099-krisoverkrisc1.zip
[download] 37% (195/519 KB)
[download] 55% (287/519 KB)
[download] 100% (519/519 KB)
[download] done: 705025-1786099-krisoverkrisc1.zip (519 KB)
```

The size returns to 532001 bytes with only the missing part fetched — curl resume really does work.

The size-validation rules:

- When the expected size is `<= 0`, **no validation is done** (GameBanana occasionally reports 0) and a finished download counts as success;
- When the expected size is > 0 and the size after curl does not match, it prints "[download] size mismatch: expected X KB, actual Y KB" and treats it as a failure; the built-in fallback validates the same way;
- 0 bytes always counts as a failure;
- The interface shows integer KB (`bytes / 1024`, truncated), so "519 KB" corresponds to 532001 bytes.

The download file name has the form `Neutraled/dl/<modId>-<fileId>-<original file name>`; the original name first has its directory stripped and keeps only safe characters (to keep a GameBanana file name containing `../` from writing somewhere else).

## 7. GameBanana API and URL Forms

The builder touches only three endpoints, all using `https://gamebanana.com/` as the Referrer and `Neutraled/0.1 (mod manager)` as the UA:

| Purpose | URL |
|---|---|
| Search | `https://gamebanana.com/apiv11/Util/Search/Results?_sModelName=Mod&_sOrder=best_match&_sSearchString=<keyword>&_nPerpage=<N>&_idGameRow=6755` |
| File table | `https://gamebanana.com/apiv11/<type>/<modId>/ProfilePage` |
| Download | the direct link given by the file table, measured as `https://gamebanana.com/dl/<fileId>` |

GameBanana's **web** addresses (for humans, for opening in a browser; the program does not use them):

| Form | Measured |
|---|---|
| `https://gamebanana.com/mods/<modId>` | HTTP 200 |
| `https://gamebanana.com/wips/<modId>` | HTTP 200 |
| `https://gamebanana.com/dl/<fileId>` | HTTP 200, and the returned byte count is **byte-for-byte identical** to the downloaded file |

The game-id filter really works (measured: changing `_idGameRow` from 6755 to 9999 turns the response body from 52 KB into a 132-byte empty result set).

## 8. Data Layout

| Path | Contents |
|---|---|
| `Neutraled/dl/queue.json` | Download queue |
| `Neutraled/dl/<modId>-<fileId>-<file name>` | Downloaded files |
| `Neutraled/blacklist.json` | Blacklist |

All three are data files; deleting them only loses the queue/blacklist and does not affect installed mods.

## ⚠️ Pitfalls

- **The search results' "download count" is always 0 and "updated time" is always empty**: the endpoint does not return these two values.
- **`--per-page` has no effect**: it is only a pass-through parameter; the number of returned entries is decided by GameBanana.
- **The command line `--install-id` / `--install-url` installs automatically**; `--queue-run` is still only responsible for downloading the queue. The historical "the command line does not install automatically" is obsolete.
- **`--block-remove` must carry the same `--kind` used when adding**, otherwise it reports "not found" and returns 1.
- **A duplicate `--block-add` still returns 0**; do not look only at the exit code.
- **The blacklist cannot affect a direct download by id**: it filters the search list only.
- **Resume exists only on the Windows + system curl path**; falling back to the built-in download re-downloads the whole file.
- A misspelled `--gb-type` does not report "invalid type"; instead the server returns a 404 or a chunk of non-JSON text, and the error message is hard to understand.

## Known Limitations

- **"Really installing into the game after downloading" was not measured**: this page covers the command-line path only, which necessarily stops at "downloaded but not installed" (exit code 2). Getting it into the game requires the web interface or a manual import, and that has not been verified in game.
- **Non-Windows platforms were not measured**: the curl branch is gated by `OperatingSystem.IsWindows()`, so other platforms always take the built-in download; the built-in download has no resume, and there is no measured record for it either.
- **curl `-m 900` is a 900-second cap per single call**: a very large mod on a slow network may time out; a retry continues from the breakpoint, but scripts must allow enough time.
- **A matching size is taken as already downloaded**: if a corrupt file in `dl` happens to have the same byte count, it is treated as a finished download and skipped (there is no checksum/hash).
- **The queue's automatic install likewise depends on the importer being injected**, so on the command line it always stops at `ready-to-install`; `--delete-after` therefore cannot delete the file either.
- **There is no linkage between any "installed" record and the search list**: `installed` in the queue only happens on the web-interface path.
- The blacklist has no "temporarily disable" switch; you can only remove entries and add them back.
