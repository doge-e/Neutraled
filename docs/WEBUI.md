# Web Interface (WEBUI)

`--web` starts a zero-dependency local web console: it binds only `127.0.0.1` and lets you manage mods / profiles / snapshots / restore points / GameBanana / the download queue / plugins / themes / language / deployment in a browser — through the same code path as the command line.

> Sister document: MANAGE.md §10 is the quick-reference table; this document is the detailed version (startup arguments, 22 JSON endpoints, security boundaries, measured output, known limitations).
> Zero dependencies: no CDN and no frontend framework are pulled in; the page is simply `Neutraled/web/index.html` + `app.js` + `style.css` and even opens offline; only GameBanana search / download needs a network connection.

---

## 1. What Problem It Solves

Doing one operation from the command line means typing a long string of switches, and reading the result means scrolling through the text output of `--xxx-list`. The web interface turns everyday operations into button clicks:

- toggling many mods at once, with each one's chapter, author and enabled state visible;
- looking over the contents of profiles / snapshots / restore points before deciding which one to apply;
- installing while browsing GameBanana search results;
- seeing the new color scheme and translation coverage immediately after switching theme or language.

It is **not**: a remote management panel (loopback only, no login), a mod editor, or a replacement for the command line. Operations the page does not offer (for example `--layer-from-base`, `--pack`, plugin install/uninstall) still require the command line.

## 2. Starting It

```powershell
ntl-gui.exe --web                                   # default port 7931, opens the browser automatically
ntl-gui.exe --web --port 8000                       # use another port
ntl-gui.exe --web --no-open                         # do not open the browser automatically
ntl-gui.exe --web --no-open --port 7933 --auto-stop # exit automatically when idle (for scripts / short tests)
```

You can also run the released exe directly (on Windows the `.exe` suffix is optional):

```powershell
& 'E:\steam\steamapps\common\DELTARUNE\Neutraled\gui\bin\Release\net9.0-windows\ntl-gui.exe' --web --no-open --port 7933 --auto-stop
```

Real output (measured, working directory = game root):

```
Game root: E:\steam\steamapps\common\DELTARUNE
[lang] loaded 7 external language packs: de, es, fr, ja, ko, ru, zh-tw (15715 translations in total)
[Web] web interface started: http://127.0.0.1:7933/
[Web] game root: E:\steam\steamapps\common\DELTARUNE
[Web] static directory: E:\steam\steamapps\common\DELTARUNE\Neutraled\web
```

| Argument | Default | Notes |
| --- | --- | --- |
| `--port <n>` | `7931` | Starting port; when it is taken it retries +1, up to 6 ports (`port`..`port+5`) |
| `--no-open` | off (the browser opens by default) | Does not call the system browser; suits remote terminals / scripts |
| `--auto-stop` | off | Idle watchdog: exits by itself when no request has arrived for the configured time (120 seconds by default) |

The `NTL_WEB_IDLE_MS` environment variable overrides the idle milliseconds of `--auto-stop`, valid range 200..86400000 (below 200 or more than one day falls back to the default 120 seconds).

### 2.1 It Listens on the Loopback Address Only

The service binds only `http://127.0.0.1:<port>/`; if that is refused by a URL ACL or similar, it steps back and tries `http://localhost:<port>/` (http.sys is more permissive with localhost). Measured and confirmed:

```powershell
Get-NetTCPConnection -LocalPort 7933 -State Listen | Select-Object LocalAddress,LocalPort,State
```

```
LocalAddress LocalPort  State
------------ ---------  -----
127.0.0.1         7933 Listen
```

Only the loopback address, never `0.0.0.0`, so other machines on the LAN cannot connect. Every request additionally verifies its origin (`req.IsLocal` and the peer address must be a loopback address); anything not local gets a 403 `{"error":"local access only"}`.

### 2.2 Port Taken → Automatically +1 (Measured)

Start one service with `--port 7933` and then a second one on the same port:

```
[Web] port 7933 is taken, switched to 7934
[Web] web interface started: http://127.0.0.1:7934/
```

When all six ports `port`..`port+5` are taken (reproduced by holding 7933..7938 with six TcpListeners):

```
[Web] cannot bind ports 7933-7938: the process cannot access the file because it is being used by another process.
```

The process exit code is 1.

### 2.3 What `--auto-stop` Really Means: an Idle Watchdog

It does not "return right after starting"; it serves as usual and stops by itself once idle for the configured time:

```powershell
$env:NTL_WEB_IDLE_MS = '1500'    # for the demo: 1.5 seconds idle
ntl-gui.exe --web --no-open --port 7933 --auto-stop
```

```
[Web] web interface started: http://127.0.0.1:7933/
[Web] game root: E:\steam\steamapps\common\DELTARUNE
[Web] static directory: E:\steam\steamapps\common\DELTARUNE\Neutraled\web
[Web] idle for 1 second with no requests, shutting the web interface down automatically
[Web] web interface stopped
```

The measured total was about 3.3 seconds (including startup) with exit code 0; without `NTL_WEB_IDLE_MS` the default 120 seconds applies.

### 2.4 Exit Codes

| Return code | Meaning |
| --- | --- |
| 0 | Normal end: `POST /api/shutdown`, Ctrl+C, or `--auto-stop` reaching its idle time |
| 1 | Port binding failed (all of `port`..`port+5` are taken, or binding is not permitted) |
| 2 | Invalid game root (the directory does not exist) |
| 3 | Already running (`WebUi.Start` called twice in the same process) |

Measured: a normal `--auto-stop` exit → `EXITCODE=0`; all six ports taken → `EXITCODE=1`.

### 2.5 How to Shut It Down

The three ways have the same effect (each prints `[Web] web interface stopped` and releases the port):

1. The "Close service" button in the page footer → `POST /api/shutdown`, measured to return `{"ok":true,"message":"shutting down"}`;
2. Ctrl+C in the console running the service;
3. For a service started with `--auto-stop`, it exits by itself when idle.

To confirm the port has been released:

```powershell
Get-NetTCPConnection -LocalPort 7933 -State Listen -ErrorAction SilentlyContinue
```

## 3. Security Boundaries

| Item | Current state |
| --- | --- |
| Binding | Binds only `127.0.0.1` (falling back to `localhost`); never listens on `0.0.0.0` |
| Origin check | Every request checks `IsLocal` + a loopback address; anything not local gets 403 |
| Authentication | **None** — no login / cookie / token: any program that can send HTTP on this machine can call every endpoint |
| Request body limit | 1 MB (`MaxBody = 1024*1024`) |
| Identifier validation | Every id (mod id, version, profile, restore point, chapter, theme, language code) goes through `SafeToken`: empty, longer than 96 characters, `..`, `/`, `\` and filename characters are rejected; invalid → 400 |
| Static files | Only files inside `web/` are allowed: anything containing `..` is rejected outright, and the resolved absolute path must also fall inside the `web/` prefix; responses carry `Cache-Control: no-store` |
| Page injection | `app.js` always writes server strings with `textContent`, never `innerHTML` |
| Destructive operations | A frontend `window.confirm` second confirmation; the endpoint itself does no "danger confirmation" (the command line's `--force` corresponds to the `force` field in the request body) |

> ⚠ **Do not treat it as a secure remote panel**: no authentication, no HTTPS, no CSRF token — its entire security model is one sentence: "only this machine can connect". To use it from several machines, put a proxy + authentication in front yourself, or keep using the command line.

## 4. The Interface: Ten Panels

The footer holds "Refresh / Close service"; the top bar has three chips showing the platform, game root and current language; the page refreshes its state automatically every 15 seconds.

| Panel | What it does | Main endpoints |
| --- | --- | --- |
| Overview | Game root / platform / version, mod counts, current profile and language; two deployment shortcuts | `/api/status`, `/api/deploy` |
| Mod management | Lists all mods (including disabled ones) with an individual toggle for each | `/api/mods`, `/api/mods/toggle` |
| Profiles | Apply / save the current state into a profile / create a new one | `/api/profiles`, `/api/profile/use`, `/api/profile/save` |
| Snapshots | View version snapshots per mod and roll back | `/api/snapshots`, `/api/snapshot/use` |
| Restore points | List restore points and restore them | `/api/restore`, `/api/restore/apply` |
| Downloads | Search GameBanana → install; run the download queue | `/api/gb/search`, `/api/gb/install`, `/api/queue`, `/api/queue/run` |
| Plugins | Read-only listing of plugins and their states | `/api/plugins` |
| Themes | View the color palette, switch themes | `/api/themes`, `/api/theme/use` |
| Language | Switch language, view translation coverage | `/api/lang`, `/api/lang/use`, `/api/lang/coverage` |
| Deploy | Choose a chapter and deploy | `/api/deploy` |

### 4.1 Overview

Shows the game root, platform, version, total / enabled mod counts, current profile, language and theme, and offers the two shortcuts "Deploy root" and "Deploy current chapter" (the current chapter is inferred from the chapter suffix in the state).

### 4.2 Mod Management

The table lists each mod's id, name, author, version, chapter and toggle. The toggle takes effect immediately (**no confirmation dialog**), with a success toast "Enabled X / Disabled X"; the enabled state is written back to that mod's own `mod.json` — the same data the GUI checkbox and `--profile-use` use.

### 4.3 Profiles

- "Apply" asks for confirmation: `Apply profile "<id>"?` / `The current mod enabled state will be overwritten.`;
- "Save into profile" asks for confirmation: `Save the current mod enabled state into profile "<name|id>"?` / `The profile's existing records will be overwritten.`;
- The "New profile" form (id + name) plus the "Create from current state" button: when the id is empty it only shows "Please fill in the id first" and sends no request.

### 4.4 Snapshots

The dropdown switches between "(all mods)" and a single mod; the table columns are modId / version / name / author / created / source / files·size / actions. "Roll back to this version" asks for confirmation: `Roll mod "<modId>" back to version <version>?` / `The existing files will be overwritten by the snapshot.`

### 4.5 Restore Points

The table columns are id / name / created / source / profile / size / data (`with data` or `manifest only`) / actions. "Restore" asks for confirmation: `Restore restore point "<id>"?` / `This will overwrite dist/ and the game data files.`; for a restore point without a data backup the second sentence becomes `This restore point has no data backup; only the manifest will be restored.`

> Restore points touch `dist/` and the game data files; make sure the game is closed before doing it (the same caveat as the command-line `--restore-apply`, see MANAGE.md §13).

### 4.6 Downloads (GameBanana)

A search box (Enter works) → "Search"; the "Install into chapter" dropdown defaults to the current chapter. The results table has the columns id / name / author / downloads / description (truncated to 160 characters) / "Install"; clicking install asks: `Install "<name>" into <chapter>?` / `The installation downloads over the network and writes into the mods/ directory.`

The queue area shows each item's id / mod / file / state / progress / error (states containing fail or error are marked red) plus two buttons:

- "Run queue (download and install)" → `POST /api/queue/run {autoInstall:true}`;
- "Run queue (download only)" → `{autoInstall:false}`.

Both ask for confirmation. The queue itself is accumulated by `--queue-add` and `--install-id` (formerly `--gb-install`) on the command line; the page merely runs it to completion.

### 4.7 Plugins

Read-only: lists plugin id, name, version, author, state, permissions and diagnostics, with states containing error / fail / invalid marked red. The note on the page reads "Plugin directory: Neutraled/plugins/<id>/plugin.json; this is a read-only view — use the command line to install/uninstall."

### 4.8 Themes

Each theme shows its name and up to 8 color swatches; the active theme is marked "In use" and the others have an "Apply" button. After switching, **the command line and the page change color together**: the colors come from the theme's `colors` dictionary and are written key by key into the page's CSS variables, with missing entries falling back to the built-in palette; `fontFamily` / `fontSize` work the same way.

### 4.9 Language

The dropdown merges "available language packs + built-in languages + the current language", with built-in ones marked "(built-in)".

- "Switch" writes `lang` in `config.json` and loads `Neutraled/lang/lang_<code>.json`;
- "View translation coverage" shows the coverage report (plain text) verbatim in the page's report box, with the return code in the title.

### 4.10 Deploy

Choose a chapter → "Start deployment" → the result is written into the page's output area. It calls the deployment hook injected by the main program, the same logic as the command-line `--deploy`; if the host did not inject the hook (for example when WebUi is embedded in another program on its own), this returns 501.

## 5. HTTP Endpoints

The endpoints all live under `/api/` and JSON is always UTF-8; `GET` returns an object or a **bare array** (note: not wrapped in `{"xxx":[...]}`); errors are always `{"error":"…"}`. The table below lists the 22 routes checked one by one against the source (11 GET + 11 POST); `HEAD` reuses the corresponding GET route (it returns only the response headers, no body).

### 5.1 Read-Only GET

| Method path | Query parameters | Returns |
| --- | --- | --- |
| `GET /api/status` | — | Object: `gameRoot` / `platform` / `chapterSuffix` / `mods` / `enabled` / `profiles[]` / `active_profile` / `lang` / `theme` / `version` / `port` / `from` |
| `GET /api/mods` | — | Bare array: `[{id,name,author,version,enabled,chapter,dir}]` |
| `GET /api/profiles` | — | Bare array: `[{id,name,description,enabled[],chapters[],active}]` |
| `GET /api/snapshots` | `modId` (optional) | Bare array: `[{modId,version,name,author,created,source,files,bytes,note}]` |
| `GET /api/restore` | — | Bare array: `[{id,name,created,from,profileId,chapters[],mods[],bytes,hasData,gameVersion}]` |
| `GET /api/gb/search` | `q` (required), `perPage` (default 15, clamped to 1..50) | `{ok,query,count,filtered,results[]}`; results elements `{id,name,model,author,profileUrl,description,downloadCount,likeCount,updated}` |
| `GET /api/queue` | — | Bare array: `[{id,modId,modName,fileName,state,error,added,updated,size,got,url,localPath}]` |
| `GET /api/plugins` | — | Bare array: `[{id,state,dir,diagnostics[],name,version,author,description,permissions[]}]` |
| `GET /api/themes` | — | `{ok,active,themes:[{id,name,author,description,builtIn,colors{},fontFamily,fontSize}]}` |
| `GET /api/lang` | — | `{ok,active,available[],builtIn[]}` |
| `GET /api/lang/coverage` | `code` (defaults to the current language) | `{ok,code,result,report}` (`report` is console text) |

### 5.2 Write Operations, POST

| Method path | Request body | Returns |
| --- | --- | --- |
| `POST /api/mods/toggle` | `{id or modId, enabled}` | `{ok,id,enabled}` |
| `POST /api/profile/use` | `{id}` | `{ok,id,changed}` |
| `POST /api/profile/save` | `{id, name?}` | `{ok,id,captured}` |
| `POST /api/snapshot/use` | `{modId, version, force?}` | `{ok,modId,version,restored}` |
| `POST /api/restore/apply` | `{id or pointId, force?}` | `{ok,id,applied}` |
| `POST /api/gb/install` | `{modId, type?, chapter?, fileId?, force?}` | `{ok,modId,code}` |
| `POST /api/queue/run` | `{autoInstall? default true, deleteAfter? default false}` | `{ok,processed}` |
| `POST /api/theme/use` | `{id}` | `{ok,id,code}` |
| `POST /api/lang/use` | `{code}` | `{ok,code}` |
| `POST /api/deploy` | `{chapter? default root}` | `{ok,chapter,code}`; hook not injected → 501 |
| `POST /api/shutdown` | — (an empty body is enough) | `{ok,message}` |

> Request bodies are always JSON (`Content-Type: application/json`) with a 1 MB limit; field names are case-sensitive, and both `id` and `modId` spellings are accepted by the endpoints that take them.

### 5.3 Measured Samples (pasted verbatim; the two `/api/lang*` items were captured on 2026-11-01 and the rest on 2026-09-26; ports 7936 / 7997)

`GET /api/status`

```
{"gameRoot":"E:\\steam\\steamapps\\common\\DELTARUNE","platform":"windows","chapterSuffix":"windows","mods":67,"enabled":45,"profiles":["rpsA","rpsOff"],"active_profile":"smoke1","lang":"zh","theme":"dark","version":"1.0.0","port":7936,"from":"web"}
```

`GET /api/lang`

```
{"ok":true,"active":"zh","available":["zh","en","de","es","fr","ja"],"builtIn":["zh","en"]}
```

`GET /api/lang/coverage`

```
{"ok":true,"code":"zh","result":0,"report":"===== Language coverage =====\r\n  total entries: 2704 (current language zh)\r\n  in-game entries: 545 (the zh table in api/)\r\n[lang] zh  total 2704  translated 2704  missing 0  coverage 100.0%"}
```

> `/api/lang/coverage`'s `result` says whether the capture succeeded (0 = success), and is **not** the coverage exit code; the coverage itself is in the `report` text and in `--lang-coverage` (currently 4 external languages are below 100%, so the CLI exits 1). Current measurements: 2704 entries in total, 545 in-game, zh/en 100%, de/es/fr/ja **69.2%** (in-game **82.3%**).

`GET /api/gb/search?q=test&perPage=200` (`perPage` was clamped to the maximum of 50; 14 hits, first two shown)

```
{"ok":true,"query":"test","count":14,"filtered":0,"results":[{"id":698708,"name":"BTCYOADSG - Custom Chart","model":"Mod","author":"The14thBananaKing","profileUrl":"https://gamebanana.com/mods/698708","description":"","downloadCount":0,"likeCount":0,"updated":""},{"id":666188,"name":"Deltarune BUT You are Queen","model":"Mod","author":"JSHGHDDFSG","profileUrl":"https://gamebanana.com/mods/666188","description":"","downloadCount":0,"likeCount":2,"updated":""}]}
```

`GET /api/themes` (first theme shown)

```
{"ok":true,"active":"dark","themes":[{"id":"dark","name":"Dark (default)","author":"Neutraled","description":"Neutraled's default dark palette (black background, blue tones, easy on the eyes over long sessions)","builtIn":true,"colors":{"bg":"#101014","panel":"#16161e","fg":"#e6e6e6","dim":"#8a8a96","border":"#2a2a38","accent":"#4fc3f7","highlight":"#ffd54f","selection":"#2f5fd0","ok":"#7ee081","warn":"#ffb74d","error":"#ff6b6b"},"fontFamily":"","fontSize":0}]}
```

### 5.4 Error Shapes (Measured)

| Situation | Status code | Body |
| --- | --- | --- |
| Unknown API route | 404 | `{"error":"unknown route: GET /api/nope"}` |
| Static file does not exist | 404 | `{"error":"resource not found: /nope.txt"}` |
| Search missing `q` | 400 | `{"error":"missing query term q"}` |
| id contains `..` or a separator | 400 | `{"error":"invalid mod id: ../evil"}`, `{"error":"invalid mod id: ../etc"}` |
| Required field missing | 400 | `{"error":"missing enabled parameter"}`, `{"error":"invalid profile id: "}` |
| Request body over 1 MB | 400 | `{"error":"request body exceeds the 1 MB limit"}` (source behavior, not measured) |
| Request body is not JSON | 400 | `{"error":"request body is not valid JSON: 'b' is an invalid start of a property name. Expected a '\"'. LineNumber: 0 \| BytePositionInLine: 1."}` |
| Non-local access | 403 | `{"error":"local access only"}` (source behavior; this machine binds loopback only, so it could not be reproduced here) |
| Deployment hook not injected | 501 | `{"error":"deployment hook not injected: set WebUi.DeployHook from the main program"}` (source behavior; the CLI injects it, so it does not occur under the command line) |
| Unhandled exception | 500 | `{"error":"failed to handle <path>: <exception message>"}` |

## 6. Static Assets

- Lookup order: `<exe directory>/web` (release layout) → `Neutraled/web` (repository layout); either location only counts as a hit if it contains `index.html`;
- When neither is found, a built-in fallback page is returned: "web/index.html not found: the web interface assets are missing, but the endpoints still run. Make sure the release package contains the web/ directory (index.html / app.js / style.css), or put them under Neutraled/web/." — **the endpoints keep working**, there are simply no panels;
- MIME: `.html/.htm`, `.js/.mjs`, `.css`, `.json`, `.svg`, `.png/.jpg/.jpeg/.gif/.ico`, `.woff2/.woff`, `.txt/.md` all have their corresponding types; anything else uses `application/octet-stream`;
- Every static response carries `Cache-Control: no-store`: after editing `app.js` a page refresh is enough, with no need to clear the cache.

Measured: `GET /` → 200 `text/html; charset=utf-8` (1101 bytes, i.e. `index.html`); `GET /style.css` → 200 `text/css; charset=utf-8` (6690 bytes).

## 7. Relation to the Command Line

- **The same code path**: WebUi itself has zero business logic and merely forwards requests to the modules' public APIs (`Profiles` / `Snapshots` / `RestorePoints` / `GbBrowse` / `DownloadQueue` / `Plugins` / `Themes` / `LangPacks`), doing exactly what switches such as `--profile-use` and `--snapshot-use` do. Changes made in the page are immediately visible on the command line and vice versa.
- Conveniences unique to the page: toggling several mods at once, palette previews, coverage text, and automatic state refresh every 15 seconds.
- Command-line only: `--layer-from-base`, `--pack`, `--plugin-install/--plugin-remove`, `--make-cjk-font`, `--cache-*`, `--i18n-*` and a large number of other switches, plus every batch operation that needs `--force`.
- `POST /api/deploy` goes through the `DeployHook` injected by the main program (in the CLI that is `DeployAll`), so deploying from the page and `--deploy` are the same logic.
- The route list and state are output by `WebUi.PrintStatus()`, but no CLI switch currently calls it (see below).

## Known Limitations

- **No authentication**: it relies only on "bind loopback only + verify the origin of every request". Any program on the same machine can call these endpoints; there is no token, no HTTPS, no CSRF token and no CORS header.
- **Not a remote / multi-user solution**: it does not listen on `0.0.0.0`, and there is no configuration option to change the bind address (changing it means editing the source and rebuilding).
- **`--port` is only the starting port**: when it is taken it retries +1, at most 6 times; the actual port is whatever the printed URL or the `port` field of `/api/status` says.
- **`--auto-stop` is an idle watchdog**: 120 seconds by default, overridable with `NTL_WEB_IDLE_MS` (200..86400000 milliseconds). It does **not** exit because "the browser was closed"; it only judges by whether HTTP requests arrive.
- **There is no `--web-status`**: `WebUi.PrintStatus()` produces a complete state / route output, but no CLI switch is wired to it (it cannot be found in `--help` either). To see the state, use the page overview or `GET /api/status`.
- **The `report` of `GET /api/lang/coverage` is console text**: the server temporarily takes over `Console.SetOut` to capture the coverage printing, so it is a human-readable string (containing `\r\n`), not a structured field.
- **The chapter dropdown only goes up to `chapter4`**: the chapter table in `app.js` is `['root','chapter1'..'chapter4']`, narrower than what the command line can express; for newer chapters use the command line, or pass `chapter` directly to the endpoint.
- **The plugin panel is read-only**: installing / uninstalling / enabling plugins still requires the command line.
- **Destructive operations have no server-side second confirmation**: `window.confirm` is frontend behavior, so a direct POST is executed.
- **Not measured** (source behavior, not reproduced on this machine): the 403 for non-local access, the 501 when the hook is not injected, the `open` / `xdg-open` branches on macOS / Linux, Ctrl+C exit, the value boundaries of `--port`, and `HEAD` requests.
- This machine only verified things on **Windows** (the default 7931 and the 7933 / 7935 / 7936 ports used in the measurements). The interface is dependency-free plain JS and should be cross-platform in theory, but it has not been run on other platforms.
- The measured output in this document comes from `gui/bin/Release/net9.0-windows/ntl-gui.exe` on 2026-09-26 (that binary was rebuilt repeatedly by Captain while the document was being written). Behavior is defined by the current source of `builder/WebUi.cs` and `web/app.js`.
