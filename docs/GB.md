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

Every command-line example in this page was really run (2026-09-26, this machine: Windows 10.0.19045 + .NET 9.0.20), and the output is pasted verbatim. `$exe` in the commands refers to:

```powershell
$exe = "E:\steam\steamapps\common\DELTARUNE\Neutraled\gui\bin\Release\net9.0-windows\ntl-gui.exe"
```

**Every GameBanana / queue / theme / language command first prints a two-line common prefix**, which is not repeated below. When these outputs were captured, `lang` in `Neutraled/config.json` was `zh`, so the prefix is in Chinese; this field also decides the builder's own printing language (setting it to `ru` turns even the builder's output into Russian; see [THEMES-LANGS.md](THEMES-LANGS.md)):

```text
游戏根: E:\steam\steamapps\common\DELTARUNE
[语言] 已加载 7 个外部语言包: de, es, fr, ja, ko, ru, zh-tw（共 15715 条译文）
```

## 1. Search: `--search`

```powershell
& $exe --search kris
# the old name works too: & $exe --gb-search kris (prints an extra [deprecated] line)
```

```text
[GB] 搜索「kris」（每页 15 条）
[GB] 序号 | id | 名称 | 作者 | 下载量 | 更新时间
[GB] 1 | 705025 | Kris over Kris THE Rory Jr. demo | Pavliggg | 0 | 
[GB] 2 | 452441 | NES Mario Over Kris Mod | TopTextBottomText | 0 | 
[GB] 3 | 601887 | Deltarune Chara Mod | des413 | 0 | 
…
[GB] 13 | 250818 | Frisk | DazzlingNikki | 0 | 
[GB] 共 13 条结果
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
[GB] mod 705025（类型 Mod）共 2 个文件
[GB] 序号 | 文件 id | 文件名 | 体积 | 说明
[GB] 1 | 1786099 | krisoverkrisc1.zip | 519 KB | THE ultimate
[GB] 2 | 1815820 | rorydemo.zip | 810 KB | demo with no Kris
```

`--gb-type` defaults to `Mod` and specifies the entry type (`Mod` / `Wip` / …). It is **not listed in `--help`** but is accepted by the implementation:

```powershell
& $exe --gb-files 705025 --gb-type Wip
# → exit code 1
# [GB] 取文件表失败: Response status code does not indicate success: 404 (Not Found).

& $exe --gb-files 705025 --gb-type NoSuchType
# → exit code 1
# [GB] 取文件表失败: 'W' is an invalid start of a value. LineNumber: 1 | BytePositionInLine: 0.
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
# [GB] 一键安装：mod 705025（类型 Mod）
# [GB] mod 705025 的文件表里没有文件 id 999999
# [GB] 可选的文件 id：1786099, 1815820

& $exe --gb-install 705025 --file 0
# → exit code 3
# [GB] 文件 id 非法：0

& $exe --gb-install 705025 --gb-type ../etc
# → exit code 3
# [GB] 类型名非法：../etc（只允许字母，最长 16 位）

& $exe --gb-install 999999999
# → exit code 1
# [GB] 安装失败: Response status code does not indicate success: 404 (Not Found).
```

A real download (this one was really run; the network download completed):

```powershell
& $exe --gb-install 705025 --file 1786099
```

```text
[GB] 一键安装：mod 705025（类型 Mod）
[GB] 选中文件：krisoverkrisc1.zip（id 1786099，519 KB）
[下载] 开始下载：705025-1786099-krisoverkrisc1.zip
[下载] 17% (92/519 KB)
[下载] 79% (412/519 KB)
    curl 第 1 次: 519 KB / 519 KB
[下载] 100% (519/519 KB)
[下载] 完成：705025-1786099-krisoverkrisc1.zip（519 KB）
[GB] 未注入导入器（ImportHook），文件已下载但未安装：E:\steam\steamapps\common\DELTARUNE\Neutraled\dl\705025-1786099-krisoverkrisc1.zip
[GB] 请让 Program.cs 启动时给 GbBrowse.ImportHook 赋值，或手工导入上面的文件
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
# [黑名单] 已加入 999001

& $exe --block-list
# [黑名单] 文件：E:\steam\steamapps\common\DELTARUNE\Neutraled\blacklist.json
# [黑名单] 共 1 条
# [黑名单] kind=id  value=999001  note=docs smoke test  added=2026-09-26 12:32:56
```

**Measured filtering effect**: after adding `Kris over Kris` to the blacklist by name and searching the same term again, 13 entries become 12 and one extra filtering-count line appears:

```text
[GB] 黑名单已过滤 1 条
[GB] 2 | 452441 | NES Mario Over Kris Mod | TopTextBottomText | 0 | 
```

Then blacklist the whole `Mod` type and the same search goes empty:

```text
[GB] 黑名单已过滤 13 条
[GB] 没有搜索结果
```

**Removal must use the same kind**, otherwise nothing is removed (measured):

```powershell
& $exe --block-remove "Kris over Kris"
# → exit code 1
# [黑名单] 没找到 Kris over Kris

& $exe --block-remove "Kris over Kris" --kind name
# → exit code 0
# [黑名单] 已移除 Kris over Kris

& $exe --block-remove Mod --kind bogus
# → exit code 1
# [黑名单] 未知 kind：bogus（可用 id/name/category）
```

Two pitfalls measured in practice:

- **Adding a duplicate still returns 0**: it first prints "[blacklist] 999001 already exists" and then still prints "[blacklist] added 999001", with exit code 0. To tell whether it was really added, look at the first line.
- **The blacklist filters the search list only**. In the source, filtering happens in exactly two places: the results of `--search` (including the old name `--gb-search`) and the search results of the web interface. `--gb-files` and `--install-id` given a mod id directly (including the old names `--gb-install` / `--fetch-mod`) are **not affected by the blacklist** — the blacklist means "do not show it to me again", not "forbid installing it".
- A broken `blacklist.json` will not crash the program: if it cannot be read it is treated as an empty table and one line "[blacklist] the file is corrupt, ignoring it: …" is printed. The file also accepts trailing commas and `//` comments, so hand-editing does not need to be too careful.

## 5. Download Queue: `--queue-*`

The queue lets you **line things up first and download them all at once later**, which suits picking several mods at a time. The queue file is `Neutraled/dl/queue.json` and the downloads go into `Neutraled/dl/`.

```powershell
& $exe --queue-add 705025 --name "Kris over Kris" --file 1786099
# [队列] 已入队：gb-705025-1786099-20260926123621（mod 705025，Kris over Kris）
# [队列] 已入队 gb-705025-1786099-20260926123621

& $exe --queue-list
# [队列] 队列文件：E:\steam\steamapps\common\DELTARUNE\Neutraled\dl\queue.json
# [队列] 序号 | id | mod | 名称 | 状态 | 文件 | 体积 | 已下载 | 说明
# [队列] 1 | gb-705025-1786099-20260926123621 | 705025 | Kris over Kris | queued | krisoverkrisc1.zip | 519 KB | 0 KB | 
# [队列] 共 1 项
```

- The entry id has the form `gb-<modId>-<fileId or 0>-<yyyyMMddHHmmss>`; when `--file` is not given, the fileId part is `0`.
- When `--name` is not given the name defaults to `GameBanana #<modId>`, and the file table is **queried once synchronously** at the same time to resolve fileId/url/size — so being online is recommended when enqueueing too, otherwise the queue holds only a mod id.
- Enqueueing the same file of the same mod again does not add a second entry; it prints "[queue] an identical entry already exists, reusing it: …".
- After a successful enqueue the command line prints one extra line "[queue] enqueued <id>" (handy for scripts to grab the id).

### Running: `--queue-run`

```powershell
& $exe --queue-run
# → exit code 1
# [队列] 开始执行：1 项
# [队列] 处理 gb-705025-1786099-20260926123621：mod 705025（Kris over Kris）
# [队列] 开始下载：gb-705025-1786099-20260926123621 → 705025-1786099-krisoverkrisc1.zip
# [队列] 下载完成：gb-705025-1786099-20260926123621（519 KB）
# [队列] 失败：gb-705025-1786099-20260926123621 → 未注入导入器（ImportHook），无法自动安装
# [队列] 执行结束：成功 0 / 失败 1 / 跳过 0
```

`--queue-run`'s return code is **1 whenever the number of failures is > 0**, so scripts can branch on the exit code directly. Download only, do not install (the recommended command-line usage):

```powershell
& $exe --queue-run --no-install
# → exit code 0
# [队列] 跳过下载（本地已有文件）：gb-705025-1786099-20260926123621
# [队列] 已就绪，等待安装（未开启自动安装）：gb-705025-1786099-20260926123621
# [队列] 执行结束：成功 1 / 失败 0 / 跳过 0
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
   `[下载] 已存在且体积相符，跳过下载：705025-1786099-krisoverkrisc1.zip（519 KB）`
2. **On Windows, the system curl is tried first** (on this machine `C:\WINDOWS\system32\curl.exe`, visible via `--platform-info`). The arguments are
   `curl.exe -s -L -m 900 -C - -A "Mozilla/5.0 (Windows NT 10.0; Win64; x64)" -e "https://gamebanana.com/" -o <file> <url>`,
   where **`-C -` is exactly the resume**, with at most 4 retries and a 1.5 second wait between attempts.
3. If curl is unavailable or fails, it falls back to the built-in HTTP download (one progress line per 10%; **no resume support**).

**Resume measured**: truncate a downloaded 532001-byte file to 200000 bytes and run the same command again:

```text
[下载] 开始下载：705025-1786099-krisoverkrisc1.zip
[下载] 37% (195/519 KB)
[下载] 55% (287/519 KB)
[下载] 100% (519/519 KB)
[下载] 完成：705025-1786099-krisoverkrisc1.zip（519 KB）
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
