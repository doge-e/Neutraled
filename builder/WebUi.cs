using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using static Neutraled.Builder.Lang;

namespace Neutraled.Builder;

/// <summary>Zero-dependency local web UI (System.Net.HttpListener, works on Windows / Linux / macOS).
/// Design rules:
///   · **Bind loopback only**: http://127.0.0.1:&lt;port&gt;/ (fall back to localhost when rejected by URL ACL); if the port is taken, retry with port +1;
///     every request also re-checks its origin and rejects non-local ones with 403 -- the web UI has no login state and must never be exposed to the LAN;
///   · **Zero business logic**: profiles / snapshots / restore points / download queue / plugins / themes / languages all delegate to the corresponding module's public API,
///     sharing one code path with the CLI (no fork where "the web UI changed it but the CLI does not recognize it"); deployment goes through the DeployHook injected by Captain;
///   · **Never crash**: every route is wrapped in try/catch and any exception becomes 500 + {"error":"..."}; missing static assets do not affect the API;
///   · Request body capped at 1 MB (the local panel has no large requests; the cap only guards against stray connections or malicious memory use).
/// Lessons learned in practice (following existing repo conventions):
///   · Opening the browser uses each platform's own command (cmd /c start / open / xdg-open), **failing silently** --
///     an unopenable browser is not a startup failure; the URL has already been printed to the console;
///   · Destructive operations (snapshot rollback / restore-point restore / deploy / queue run) are double-confirmed in the frontend; the server only validates and forwards parameters;
///   · Every id coming from JSON / the query string (modId, version, profile id, restore-point id, chapter) goes through SafeToken first,
///     rejecting .. and path separators to prevent path traversal of any kind.</summary>
public static class WebUi
{
    /// <summary>Deploy callback (gameRoot, chapter) -&gt; exitCode; injected by Program.cs (points to the existing deploy flow with --web).
    /// When not injected, /api/deploy returns 501 and all other endpoints remain usable.</summary>
    public static Func<string, string, int>? DeployHook { get; set; }

    /// <summary>Whether the service is running (false after Stop / POST /api/shutdown).</summary>
    public static bool IsRunning { get; private set; }

    /// <summary>The actually bound port (port conflicts automatically increment by 1; Start's result follows this).</summary>
    public static int Port { get; private set; }

    private const int DefaultPort = 7931;
    private const int MaxBody = 1024 * 1024;   // 1 MB
    private const int MaxPortTries = 6;        // First attempt + up to 5 incremental retries
    private const int IdleDefaultMs = 120_000; // Idle limit for --auto-stop: exit on its own after this long without a request

    private static readonly object Gate = new();
    private static readonly object ConsoleGate = new();
    private static readonly ManualResetEventSlim StopEvent = new(false);

    private static HttpListener? _listener;
    private static string _gameRoot = "";
    private static string _webRoot = "";
    private static string _lastBindError = "";
    private static int _requestedPort = DefaultPort;
    private static volatile bool _stopping;
    private static long _lastActivity;         // Time of the most recent request (TickCount64); the idle watchdog uses it to decide "is anyone still using this"

    /// <summary>All registered API routes (PrintStatus prints them one per line so they can be asserted with grep).</summary>
    private static readonly string[] ApiRoutes =
    {
        "GET /api/status", "GET /api/chapters", "GET /api/mods", "POST /api/mods/toggle",
        "GET /api/profiles", "POST /api/profile/use", "POST /api/profile/save",
        "GET /api/snapshots", "POST /api/snapshot/use",
        "GET /api/restore", "POST /api/restore/apply",
        "GET /api/gb/search", "POST /api/gb/install",
        "GET /api/queue", "POST /api/queue/run",
        "GET /api/plugins",
        "GET /api/themes", "POST /api/theme/use",
        "GET /api/lang", "POST /api/lang/use", "GET /api/lang/coverage",
        "POST /api/deploy", "GET /api/capabilities", "POST /api/shutdown"
    };

    // ================================================================= Lifecycle

    /// <summary>Start the local web UI.
    /// Return codes: 0 = normal exit (including POST /api/shutdown and Ctrl+C); 1 = port binding failed ({port}..{port+5} all taken or no permission);
    ///         2 = invalid game root (directory does not exist); 3 = already running (repeated call).
    /// With autoStop=true: serves normally, but stops itself after NTL_WEB_IDLE_MS (120 seconds by default) without requests --
    /// so the CLI's --web --auto-stop is actually usable (not "start and return" with the process dying along with Main) and does not hang forever;
    /// with false it blocks until Ctrl+C or /api/shutdown.</summary>
    public static int Start(string gameRoot, int port = DefaultPort, bool openBrowser = true, bool autoStop = false)
    {
        if (string.IsNullOrWhiteSpace(gameRoot) || !Directory.Exists(gameRoot))
        {
            Paths.Log("[Web] " + L("游戏根不存在: {0}", gameRoot ?? "(null)"));
            return 2;
        }

        lock (Gate)
        {
            if (IsRunning)
            {
                Paths.Log("[Web] " + L("网页界面已在运行: {0}", Url()));
                return 3;
            }

            _gameRoot = Path.GetFullPath(gameRoot);
            _requestedPort = port;
            _stopping = false;
            _lastBindError = "";
            StopEvent.Reset();
            _webRoot = LocateWebRoot(_gameRoot);

            HttpListener? listener = null;
            int bound = 0;
            for (int i = 0; i < MaxPortTries && listener == null; i++)
            {
                int tryPort = port + i;
                if (tryPort <= 0 || tryPort > 65535) break;
                // For each port, try 127.0.0.1 first (truly local-only); fall back to localhost when rejected by URL ACL (http.sys is more permissive with localhost)
                foreach (var host in new[] { "127.0.0.1", "localhost" })
                {
                    var cand = new HttpListener();
                    cand.Prefixes.Add("http://" + host + ":" + tryPort + "/");
                    try
                    {
                        cand.Start();
                        listener = cand;
                        bound = tryPort;
                        break;
                    }
                    catch (Exception ex)
                    {
                        _lastBindError = ex.Message;
                        try { cand.Close(); } catch { /* Candidate is already discarded; ignore close errors */ }
                    }
                }
            }

            if (listener == null)
            {
                Paths.Log("[Web] " + L("无法绑定端口 {0}-{1}: {2}", port, port + MaxPortTries - 1, _lastBindError));
                return 1;
            }

            _listener = listener;
            Port = bound;
            IsRunning = true;
            if (bound != port) Paths.Log("[Web] " + L("端口 {0} 被占用，已改用 {1}", port, bound));
        }

        var url = Url();
        Paths.Log("[Web] " + L("网页界面已启动: {0}", url));
        Paths.Log("[Web] " + L("游戏根: {0}", _gameRoot));
        Paths.Log("[Web] " + L("静态目录: {0}", _webRoot.Length > 0 ? _webRoot : L("(未找到 web/，改用内置页面)")));
        if (openBrowser) OpenBrowser(url);

        // The thread is always a background thread: the actual "keeping the process alive" is done by the wait below; the thread itself must not pin the process.
        var accept = new Thread(AcceptLoop) { IsBackground = true, Name = "ntl-web-accept" };
        accept.Start();

        ConsoleCancelEventHandler onCancel = (s, e) => { e.Cancel = true; StopEvent.Set(); };
        Console.CancelKeyPress += onCancel;
        try
        {
            if (autoStop) WaitIdle(IdleMs());   // Auto-stop mode: keep serving while requests arrive, exit once idle long enough
            else StopEvent.Wait();              // Resident mode: wait for Ctrl+C or POST /api/shutdown
        }
        finally { Console.CancelKeyPress -= onCancel; }

        if (IsRunning) Stop();
        Paths.Log("[Web] " + L("网页界面已停止"));
        return 0;
    }

    /// <summary>Idle limit in milliseconds: 2 minutes by default, overridable via the NTL_WEB_IDLE_MS environment variable (for automated verification).</summary>
    private static int IdleMs()
    {
        var raw = Environment.GetEnvironmentVariable("NTL_WEB_IDLE_MS");
        if (int.TryParse(raw, out var ms) && ms >= 200 && ms <= 86_400_000) return ms;
        return IdleDefaultMs;
    }

    /// <summary>The autoStop wait loop: check "last activity time" every 200 ms and stop once the idle limit is reached.</summary>
    private static void WaitIdle(int idleMs)
    {
        Touch();
        while (!StopEvent.Wait(200))
        {
            if (Environment.TickCount64 - Interlocked.Read(ref _lastActivity) < idleMs) continue;
            Paths.Log("[Web] " + L("空闲 {0} 秒无请求，网页界面自动关闭", Math.Max(1, idleMs / 1000)));
            break;
        }
    }

    /// <summary>Record one activity (any request counts) for the idle watchdog.</summary>
    private static void Touch() => Interlocked.Exchange(ref _lastActivity, Environment.TickCount64);

    /// <summary>Stop the service. Returns 0 = stopped; 1 = it was not running.</summary>
    public static int Stop()
    {
        lock (Gate)
        {
            StopEvent.Set();
            if (!IsRunning && _listener == null) return 1;
            _stopping = true;
            IsRunning = false;
            var l = _listener;
            _listener = null;
            try { l?.Stop(); } catch { /* Ignore all exceptions during shutdown */ }
            try { l?.Close(); } catch { }
            return 0;
        }
    }

    /// <summary>Human-readable output for --web-status (status / address / game root / static directory / route list).</summary>
    public static void PrintStatus()
    {
        Paths.Log("[Web] " + L("状态: {0}", IsRunning ? L("运行中") : L("未运行")));
        if (IsRunning)
        {
            Paths.Log("[Web] " + L("地址: {0}", Url()));
            Paths.Log("[Web] " + L("游戏根: {0}", _gameRoot));
            Paths.Log("[Web] " + L("静态目录: {0}", _webRoot.Length > 0 ? _webRoot : L("(未找到 web/，改用内置页面)")));
        }
        else
        {
            Paths.Log("[Web] " + L("默认端口: {0}", DefaultPort));
            Paths.Log("[Web] " + L("用法: 由主程序把 WebUi.Start(gameRoot, port, openBrowser, autoStop) 接进 CLI"));
        }
        Paths.Log("[Web] " + L("路由: {0} 个", ApiRoutes.Length));
        foreach (var r in ApiRoutes) Paths.Log("[Web]   " + r);
    }

    private static string Url() => "http://127.0.0.1:" + (IsRunning ? Port : _requestedPort) + "/";

    // ================================================================= Accept loop

    private static void AcceptLoop()
    {
        var l = _listener;
        if (l == null) return;
        while (!_stopping)
        {
            HttpListenerContext ctx;
            try { ctx = l.GetContext(); }
            catch { break; }   // Stop/Close makes GetContext throw; that is the exit signal
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try { HandleAsync(ctx).GetAwaiter().GetResult(); }
                catch (Exception ex) { Fail(ctx, 500, L("服务器内部错误: {0}", ex.Message)); }
            });
        }
    }

    // ================================================================= Routing

    private static async Task HandleAsync(HttpListenerContext ctx)
    {
        var req = ctx.Request;
        var path = req.Url?.AbsolutePath ?? "/";
        var method = (req.HttpMethod ?? "GET").ToUpperInvariant();
        Touch();   // Idle watchdog: any request counts as "someone is using it"
        // HEAD reuses the GET route but writes no body: writing a body for HEAD in HttpListener throws and resets the connection (RST)
        if (method == "HEAD") method = "GET";

        // Local only: the prefix is already a loopback address; check once more here (belt and braces, in case someone relaxes the prefix later)
        if (!req.IsLocal || !IsLoopback(req.RemoteEndPoint))
        {
            Fail(ctx, 403, L("只允许本机访问"));
            return;
        }

        // Static files (web/index.html, app.js, style.css and other bundled assets)
        if (method == "GET" && !path.StartsWith("/api/", StringComparison.Ordinal))
        {
            if (path == "/" || path.Equals("/index.html", StringComparison.OrdinalIgnoreCase)) { ServeIndex(ctx); return; }
            if (path.Equals("/favicon.ico", StringComparison.OrdinalIgnoreCase)) { ServeFavicon(ctx); return; }
            if (ServeStatic(ctx, path)) return;
            Fail(ctx, 404, L("找不到资源: {0}", path));
            return;
        }

        try
        {
            // The POST body must be fully read before writing the response (HttpListener resets the connection for partially read requests)
            JsonObject body = method == "POST" ? ReadBody(req) : new JsonObject();

            switch (method + " " + path)
            {
                case "POST /api/shutdown":
                    Json(ctx, 200, new JsonObject { ["ok"] = true, ["message"] = L("正在关闭") });
                    StopEvent.Set();
                    return;

                case "GET /api/capabilities":
                    // C4 P1-11: same source as CLI --frontend-matrix --json (the same BuildJson), making field-by-field comparison easy.
                    Json(ctx, 200, FrontendMatrix.BuildJson());
                    return;

                case "GET /api/status":
                {
                    var leaves = ScanAll();
                    var groups = GroupMods(leaves);
                    var profIds = new JsonArray();
                    foreach (var p in Profiles.List(_gameRoot)) profIds.Add(Str(Obj(p), "id", "Id"));
                    Json(ctx, 200, new JsonObject
                    {
                        ["gameRoot"] = _gameRoot,
                        ["platform"] = Platform.Name,
                        ["chapterSuffix"] = Platform.ChapterSuffix(_gameRoot),
                        // Same convention as GET /api/mods: aggregate by mod Id (a multi-chapter mod counts once); leaf entries are exposed separately as leafMods.
                        ["mods"] = groups.Count,
                        ["leafMods"] = leaves.Count,
                        ["enabled"] = groups.Count(g => g.Leaves.All(x => x.Enabled)),
                        ["partial"] = groups.Count(g => g.Leaves.Any(x => x.Enabled) && !g.Leaves.All(x => x.Enabled)),
                        ["profiles"] = profIds,
                        ["active_profile"] = Profiles.ActiveId(_gameRoot),
                        ["lang"] = CurrentLang(),
                        ["theme"] = Themes.ActiveId(_gameRoot),
                        ["version"] = Paths.ApiVersion(),
                        ["port"] = Port,
                        ["from"] = "web"
                    });
                    return;
                }

                case "GET /api/chapters":
                {
                    Json(ctx, 200, new JsonObject
                    {
                        ["ok"] = true,
                        ["chapters"] = BuildChapterArray()
                    });
                    return;
                }

                case "GET /api/mods":
                {
                    var arr = new JsonArray();
                    foreach (var g in GroupMods(ScanAll()))
                    {
                        var first = g.Leaves[0];
                        var enabled = g.Leaves.All(x => x.Enabled);
                        var state = enabled ? "all" : g.Leaves.Any(x => x.Enabled) ? "partial" : "none";
                        var chapters = new JsonArray();
                        foreach (var ch in g.Leaves.Select(x => x.Chapter ?? "")
                                     .Where(x => x.Length > 0)
                                     .Distinct(StringComparer.OrdinalIgnoreCase)
                                     .OrderBy(x => ChapterOrder(x)).ThenBy(x => x, StringComparer.OrdinalIgnoreCase))
                            chapters.Add(ch);
                        arr.Add(new JsonObject
                        {
                            ["id"] = g.Id,
                            ["name"] = g.Leaves.Select(x => x.Name).FirstOrDefault(x => !string.IsNullOrWhiteSpace(x)) ?? "",
                            ["author"] = g.Leaves.Select(x => x.Author).FirstOrDefault(x => !string.IsNullOrWhiteSpace(x)) ?? "",
                            ["version"] = g.Leaves.Select(x => x.Version).FirstOrDefault(x => !string.IsNullOrWhiteSpace(x)) ?? "",
                            ["enabled"] = enabled,
                            ["enabledState"] = state,
                            ["chapters"] = chapters,
                            ["chapter"] = string.Join(", ", chapters.Select(x => x?.ToString() ?? "")),
                            ["leafCount"] = g.Leaves.Count,
                            ["dir"] = first.Dir
                        });
                    }
                    Json(ctx, 200, arr);
                    return;
                }

                case "POST /api/mods/toggle":
                {
                    var id = Str(body, "id", "modId");
                    if (!SafeToken(id)) throw new WebBadRequest(L("mod id 非法: {0}", id));
                    if (Pick(body, "enabled", "Enabled") == null) throw new WebBadRequest(L("缺少 enabled 参数"));
                    bool want = Flag(body, "enabled", "Enabled");

                    // WEB-08: aggregate by mod Id; enable/disable must cover every leaf with the same Id (a multi-chapter mod must not change only the first).
                    var hits = ScanAll().Where(x => string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase)).ToList();
                    if (hits.Count == 0) { Fail(ctx, 404, L("找不到 mod: {0}", id)); return; }

                    int changed = 0;
                    foreach (var hit in hits)
                    {
                        if (hit.Enabled == want) continue;
                        Profiles.RewriteModEnabled(_gameRoot, hit, want);
                        changed++;
                    }
                    Json(ctx, 200, new JsonObject
                    {
                        ["ok"] = true,
                        ["id"] = hits[0].Id,
                        ["enabled"] = want,
                        ["changed"] = changed,
                        ["leafCount"] = hits.Count
                    });
                    return;
                }

                case "GET /api/profiles":
                {
                    var active = Profiles.ActiveId(_gameRoot);
                    var arr = new JsonArray();
                    foreach (var p in Profiles.List(_gameRoot))
                    {
                        var o = Obj(p);
                        var id = Str(o, "id", "Id");
                        arr.Add(new JsonObject
                        {
                            ["id"] = id,
                            ["name"] = Str(o, "name", "Name"),
                            ["description"] = Str(o, "description", "Description"),
                            ["enabled"] = Pick(o, "enabled", "Enabled") ?? new JsonArray(),
                            ["chapters"] = Pick(o, "chapters", "Chapters") ?? new JsonArray(),
                            ["active"] = string.Equals(id, active, StringComparison.OrdinalIgnoreCase)
                        });
                    }
                    Json(ctx, 200, arr);
                    return;
                }

                case "POST /api/profile/use":
                {
                    var id = Str(body, "id");
                    if (!SafeToken(id)) throw new WebBadRequest(L("配置档 id 非法: {0}", id));
                    int changed = Profiles.Apply(_gameRoot, id);
                    if (changed < 0) { Fail(ctx, 404, L("找不到配置档: {0}", id)); return; }
                    Json(ctx, 200, new JsonObject { ["ok"] = true, ["id"] = id, ["changed"] = changed });
                    return;
                }

                case "POST /api/profile/save":
                {
                    var id = Str(body, "id");
                    if (!SafeToken(id)) throw new WebBadRequest(L("配置档 id 非法: {0}", id));
                    var name = Str(body, "name");
                    if (Profiles.Load(_gameRoot, id) == null)
                        Profiles.Create(_gameRoot, id, string.IsNullOrWhiteSpace(name) ? id : name);
                    int n = Profiles.CaptureFromLive(_gameRoot, id);
                    if (n < 0) { Fail(ctx, 400, L("配置档 id 非法: {0}", id)); return; }
                    Json(ctx, 200, new JsonObject { ["ok"] = true, ["id"] = id, ["captured"] = n });
                    return;
                }

                case "GET /api/snapshots":
                {
                    var modId = (req.QueryString["modId"] ?? "").Trim();
                    if (modId.Length > 0 && !SafeToken(modId)) throw new WebBadRequest(L("mod id 非法: {0}", modId));
                    var arr = new JsonArray();
                    foreach (var s in Snapshots.List(_gameRoot, modId.Length > 0 ? modId : null))
                    {
                        var o = Obj(s);
                        arr.Add(new JsonObject
                        {
                            ["modId"] = Str(o, "modId", "ModId"),
                            ["version"] = Str(o, "version", "Version"),
                            ["name"] = Str(o, "name", "Name"),
                            ["author"] = Str(o, "author", "Author"),
                            ["created"] = Str(o, "created", "Created"),
                            ["source"] = Str(o, "source", "Source"),
                            ["files"] = Long(o, "files", "Files"),
                            ["bytes"] = Long(o, "bytes", "Bytes"),
                            ["note"] = Str(o, "note", "Note")
                        });
                    }
                    Json(ctx, 200, arr);
                    return;
                }

                case "POST /api/snapshot/use":
                {
                    var modId = Str(body, "modId", "id");
                    var version = Str(body, "version");
                    if (!SafeToken(modId)) throw new WebBadRequest(L("mod id 非法: {0}", modId));
                    if (!SafeToken(version)) throw new WebBadRequest(L("快照版本非法: {0}", version));
                    bool force = Flag(body, "force", "Force");
                    int n = Snapshots.Use(_gameRoot, modId, version, force);
                    if (n < 0) { Fail(ctx, 404, L("快照不存在或回切失败: {0} @ {1}", modId, version)); return; }
                    Json(ctx, 200, new JsonObject { ["ok"] = true, ["modId"] = modId, ["version"] = version, ["restored"] = n });
                    return;
                }

                case "GET /api/restore":
                {
                    var arr = new JsonArray();
                    foreach (var p in RestorePoints.List(_gameRoot))
                    {
                        var o = Obj(p);
                        arr.Add(new JsonObject
                        {
                            ["id"] = Str(o, "id", "Id"),
                            ["name"] = Str(o, "name", "Name"),
                            ["created"] = Str(o, "created", "Created"),
                            ["from"] = Str(o, "from", "From"),
                            ["profileId"] = Str(o, "profileId", "ProfileId"),
                            ["chapters"] = Pick(o, "chapters", "Chapters") ?? new JsonArray(),
                            ["mods"] = Pick(o, "mods", "Mods") ?? new JsonArray(),
                            ["bytes"] = Long(o, "bytes", "Bytes"),
                            ["hasData"] = Flag(o, "hasData", "HasData"),
                            ["gameVersion"] = Str(o, "gameVersion", "GameVersion")
                        });
                    }
                    Json(ctx, 200, arr);
                    return;
                }

                case "POST /api/restore/apply":
                {
                    var id = Str(body, "id", "pointId");
                    if (!SafeToken(id)) throw new WebBadRequest(L("恢复点 id 非法: {0}", id));
                    bool force = Flag(body, "force", "Force");
                    int n = RestorePoints.Apply(_gameRoot, id, force);
                    if (n == 1) { Fail(ctx, 400, L("恢复点 id 非法: {0}", id)); return; }
                    if (n == 2) { Fail(ctx, 404, L("找不到恢复点或没有数据副本: {0}", id)); return; }
                    if (n == 3) { Fail(ctx, 409, L("游戏正在运行，请先关闭游戏再恢复: {0}", id)); return; }
                    Json(ctx, 200, new JsonObject { ["ok"] = true, ["id"] = id, ["applied"] = n });
                    return;
                }

                case "GET /api/gb/search":
                {
                    var q = (req.QueryString["q"] ?? "").Trim();
                    if (q.Length == 0) throw new WebBadRequest(L("缺少查询词 q"));
                    int perPage = 15;
                    if (int.TryParse(req.QueryString["perPage"], out var pp)) perPage = Math.Clamp(pp, 1, 50);

                    var hits = await GameBanana.SearchAsync(q, perPage);
                    int filtered = Blacklist.FilterOut(_gameRoot, hits);

                    var arr = new JsonArray();
                    foreach (var h in hits)
                    {
                        var o = Obj(h);
                        arr.Add(new JsonObject
                        {
                            ["id"] = Long(o, "id", "Id"),
                            ["name"] = Str(o, "name", "Name"),
                            ["model"] = Str(o, "model", "Model"),
                            ["author"] = Str(o, "author", "Author"),
                            ["profileUrl"] = Str(o, "profileUrl", "ProfileUrl"),
                            ["description"] = Str(o, "description", "Description"),
                            ["downloadCount"] = Long(o, "downloadCount", "DownloadCount"),
                            ["likeCount"] = Long(o, "likeCount", "LikeCount"),
                            ["updated"] = Str(o, "updated", "Updated")
                        });
                    }
                    Json(ctx, 200, new JsonObject
                    {
                        ["ok"] = true,
                        ["query"] = q,
                        ["count"] = arr.Count,
                        ["filtered"] = filtered,
                        ["results"] = arr
                    });
                    return;
                }

                case "POST /api/gb/install":
                {
                    var modIdText = Str(body, "modId", "id");
                    if (!int.TryParse(modIdText, out var modId) || modId <= 0)
                        throw new WebBadRequest(L("modId 非法: {0}", modIdText));
                    var type = Str(body, "type");
                    var chapter = Str(body, "chapter");
                    if (chapter.Length > 0 && !SafeToken(chapter)) throw new WebBadRequest(L("章节名非法: {0}", chapter));
                    int? fileId = int.TryParse(Str(body, "fileId"), out var fid) && fid > 0 ? fid : null;
                    bool force = Flag(body, "force", "Force");

                    int code = await GbBrowse.Install(_gameRoot, modId,
                        type.Length > 0 ? type : null,
                        fileId,
                        chapter.Length > 0 ? chapter : null,
                        force);
                    Json(ctx, 200, new JsonObject { ["ok"] = code == 0, ["modId"] = modId, ["code"] = code });
                    return;
                }

                case "GET /api/queue":
                {
                    var arr = new JsonArray();
                    foreach (var it in DownloadQueue.List(_gameRoot))
                    {
                        var o = Obj(it);
                        arr.Add(new JsonObject
                        {
                            ["id"] = Str(o, "id", "Id"),
                            ["modId"] = Long(o, "modId", "ModId"),
                            ["modName"] = Str(o, "modName", "ModName"),
                            ["fileName"] = Str(o, "fileName", "FileName"),
                            ["state"] = Str(o, "state", "State"),
                            ["error"] = Str(o, "error", "Error"),
                            ["added"] = Str(o, "added", "Added"),
                            ["updated"] = Str(o, "updated", "Updated"),
                            ["size"] = Long(o, "size", "Size"),
                            ["got"] = Long(o, "got", "Got"),
                            ["url"] = Str(o, "url", "Url"),
                            ["localPath"] = Str(o, "localPath", "LocalPath")
                        });
                    }
                    Json(ctx, 200, arr);
                    return;
                }

                case "POST /api/queue/run":
                {
                    bool autoInstall = Pick(body, "autoInstall") == null || Flag(body, "autoInstall");
                    bool deleteAfter = Flag(body, "deleteAfter");
                    int n = DownloadQueue.Run(_gameRoot, autoInstall, deleteAfter);
                    Json(ctx, 200, new JsonObject { ["ok"] = true, ["processed"] = n });
                    return;
                }

                case "GET /api/plugins":
                {
                    var arr = new JsonArray();
                    foreach (var p in Plugins.List(_gameRoot))
                    {
                        var o = Obj(p);
                        var manifest = Pick(o, "manifest", "Manifest") as JsonObject;
                        arr.Add(new JsonObject
                        {
                            ["id"] = Str(o, "id", "Id"),
                            ["state"] = Str(o, "state", "State"),
                            ["dir"] = Str(o, "dir", "Dir"),
                            ["diagnostics"] = Pick(o, "diagnostics", "Diagnostics") ?? new JsonArray(),
                            ["name"] = manifest != null ? Str(manifest, "name", "Name") : "",
                            ["version"] = manifest != null ? Str(manifest, "version", "Version") : "",
                            ["author"] = manifest != null ? Str(manifest, "author", "Author") : "",
                            ["description"] = manifest != null ? Str(manifest, "description", "Description") : "",
                            ["permissions"] = (manifest != null ? Pick(manifest, "permissions", "Permissions") : null) ?? new JsonArray()
                        });
                    }
                    Json(ctx, 200, arr);
                    return;
                }

                case "GET /api/themes":
                {
                    var arr = new JsonArray();
                    foreach (var t in Themes.List(_gameRoot))
                    {
                        var o = Obj(t);
                        arr.Add(new JsonObject
                        {
                            ["id"] = Str(o, "id", "Id"),
                            ["name"] = Str(o, "name", "Name"),
                            ["author"] = Str(o, "author", "Author"),
                            ["description"] = Str(o, "description", "Description"),
                            ["builtIn"] = Flag(o, "builtIn", "BuiltIn"),
                            ["colors"] = Pick(o, "colors", "Colors") ?? new JsonObject(),
                            ["fontFamily"] = Str(o, "fontFamily", "FontFamily"),
                            ["fontSize"] = Long(o, "fontSize", "FontSize")
                        });
                    }
                    Json(ctx, 200, new JsonObject
                    {
                        ["ok"] = true,
                        ["active"] = Themes.ActiveId(_gameRoot),
                        ["themes"] = arr
                    });
                    return;
                }

                case "POST /api/theme/use":
                {
                    var id = Str(body, "id");
                    if (!SafeToken(id)) throw new WebBadRequest(L("主题 id 非法: {0}", id));
                    int code = Themes.Use(_gameRoot, id);
                    Json(ctx, 200, new JsonObject { ["ok"] = code == 0, ["id"] = id, ["code"] = code });
                    return;
                }

                case "GET /api/lang":
                {
                    var arr = new JsonArray();
                    foreach (var code in LangPacks.Available(_gameRoot)) arr.Add(code);
                    var builtIn = new JsonArray();
                    foreach (var code in LangPacks.BuiltIn) builtIn.Add(code);
                    Json(ctx, 200, new JsonObject
                    {
                        ["ok"] = true,
                        ["active"] = CurrentLang(),
                        ["available"] = arr,
                        ["builtIn"] = builtIn
                    });
                    return;
                }

                case "POST /api/lang/use":
                {
                    var code = Str(body, "code");
                    if (!SafeToken(code)) throw new WebBadRequest(L("语言代码非法: {0}", code));
                    ConfigFile.Set(_gameRoot, "lang", code);
                    LangPacks.LoadExternal(_gameRoot, code);   // Load external language packs into the table before switching, so translations are not missing right after the switch
                    Lang.SetCode(code);
                    Json(ctx, 200, new JsonObject { ["ok"] = true, ["code"] = code });
                    return;
                }

                case "GET /api/lang/coverage":
                {
                    var code = (req.QueryString["code"] ?? "").Trim();
                    if (code.Length == 0) code = CurrentLang();
                    if (!SafeToken(code)) throw new WebBadRequest(L("语言代码非法: {0}", code));
                    // WEB-10: the query language must be a real available language (built-in zh/en + lang/lang_*.json); otherwise return the available list.
                    var available = LangPacks.Available(_gameRoot);
                    if (!available.Any(x => string.Equals(x, code, StringComparison.OrdinalIgnoreCase)))
                    {
                        var langs = new JsonArray();
                        foreach (var l in available) langs.Add(l);
                        Json(ctx, 400, new JsonObject
                        {
                            ["ok"] = false,
                            ["error"] = L("未知语言代码: {0}", code),
                            ["code"] = code,
                            ["languages"] = langs
                        });
                        return;
                    }
                    int result;
                    var report = CaptureConsole(() => LangPacks.Coverage(_gameRoot, code), out result);
                    // WEB-11: Coverage's report header is a fixed string from LangPacks (current UI language / zh baseline);
                    // here the web layer adds the queried code and the baseline-language note without changing the CLI output contract.
                    var reportText = CoverageReportForCode(report.Trim(), code);
                    Json(ctx, 200, new JsonObject
                    {
                        ["ok"] = true,
                        ["code"] = code,
                        ["result"] = result,
                        ["report"] = reportText
                    });
                    return;
                }

                case "POST /api/deploy":
                {
                    var hook = DeployHook;
                    if (hook == null)
                    {
                        Fail(ctx, 501, L("部署钩子未注入：请由主程序设置 WebUi.DeployHook"));
                        return;
                    }
                    var chapter = Str(body, "chapter");
                    if (chapter.Length == 0) chapter = "root";
                    if (!SafeToken(chapter)) throw new WebBadRequest(L("章节名非法: {0}", chapter));
                    int code = hook(_gameRoot, chapter);
                    if (code != 0)
                    {
                        Fail(ctx, 500, L("部署失败（返回码 {0}）: {1}", code, chapter));
                        return;
                    }
                    Json(ctx, 200, new JsonObject { ["ok"] = true, ["chapter"] = chapter, ["code"] = code });
                    return;
                }
            }

            Fail(ctx, 404, L("未知路由: {0} {1}", method, path));
        }
        catch (WebBadRequest ex)
        {
            Fail(ctx, 400, ex.Message);
        }
        catch (Exception ex)
        {
            Fail(ctx, 500, L("处理 {0} 失败: {1}", path, ex.Message));
        }
    }

    // ================================================================= Static files

    /// <summary>Locate the web directory: (1) &lt;exe dir&gt;/web (standalone layout of the release package) (2) &lt;Neutraled&gt;/web (repo layout).</summary>
    private static string LocateWebRoot(string gameRoot)
    {
        foreach (var cand in new[]
                 {
                     Path.Combine(AppContext.BaseDirectory, "web"),
                     Path.Combine(Paths.NeutraledRoot(gameRoot), "web")
                 })
        {
            try { if (File.Exists(Path.Combine(cand, "index.html"))) return Path.GetFullPath(cand); }
            catch { /* If the path is invalid, continue with the next candidate */ }
        }
        return "";
    }

    private static void ServeIndex(HttpListenerContext ctx)
    {
        if (_webRoot.Length > 0 && ServeStatic(ctx, "/index.html")) return;
        WriteText(ctx, 200, "text/html; charset=utf-8", FallbackPage());
    }

    /// <summary>Fallback page for missing static assets (the service itself remains usable, just without the panel).</summary>
    private static string FallbackPage()
    {
        var sb = new StringBuilder();
        sb.Append("<!doctype html><html lang=\"zh\"><head><meta charset=\"utf-8\"><title>Neutraled</title></head>");
        sb.Append("<body style=\"font-family:system-ui;background:#14161a;color:#e8e8ea;padding:2rem;line-height:1.7\">");
        sb.Append("<h1>Neutraled</h1>");
        sb.Append("<p>").Append(L("未找到 web/index.html：网页界面资源缺失，接口仍在运行。请确认发布包里包含 web/ 目录（index.html / app.js / style.css），或把它们放进 Neutraled/web/ 下。")).Append("</p>");
        sb.Append("<p>").Append(L("可用接口: {0}", "/api/status")).Append("</p>");
        sb.Append("</body></html>");
        return sb.ToString();
    }

    private static bool ServeStatic(HttpListenerContext ctx, string path)
    {
        if (_webRoot.Length == 0) return false;
        var rel = path.TrimStart('/');
        if (rel.Length == 0) rel = "index.html";
        if (rel.Contains("..")) return false;
        string full;
        try { full = Path.GetFullPath(Path.Combine(_webRoot, rel.Replace('/', Path.DirectorySeparatorChar))); }
        catch { return false; }
        // Prefix check: the resolved absolute path must still be inside the web/ directory; never read outside it
        if (!full.StartsWith(_webRoot + Path.DirectorySeparatorChar, StringComparison.Ordinal)) return false;
        if (!File.Exists(full)) return false;
        try
        {
            var bytes = File.ReadAllBytes(full);
            ctx.Response.StatusCode = 200;
            ctx.Response.ContentType = MimeOf(full);
            ctx.Response.Headers["Cache-Control"] = "no-store";   // During development, editing app.js takes effect on refresh
            ctx.Response.ContentLength64 = bytes.Length;
            if (!HeadOnly(ctx)) ctx.Response.OutputStream.Write(bytes, 0, bytes.Length);
            ctx.Response.Close();
            return true;
        }
        catch { return false; }
    }

    private static string MimeOf(string file)
    {
        switch (Path.GetExtension(file).ToLowerInvariant())
        {
            case ".html":
            case ".htm": return "text/html; charset=utf-8";
            case ".js":
            case ".mjs": return "text/javascript; charset=utf-8";
            case ".css": return "text/css; charset=utf-8";
            case ".json": return "application/json; charset=utf-8";
            case ".svg": return "image/svg+xml";
            case ".png": return "image/png";
            case ".jpg":
            case ".jpeg": return "image/jpeg";
            case ".gif": return "image/gif";
            case ".ico": return "image/x-icon";
            case ".woff2": return "font/woff2";
            case ".woff": return "font/woff";
            case ".txt":
            case ".md": return "text/plain; charset=utf-8";
            default: return "application/octet-stream";
        }
    }

    // ================================================================= Browser

    /// <summary>Open the default browser the platform's own way; fail silently (an unopenable browser is not a startup failure).</summary>
    private static void OpenBrowser(string url)
    {
        try
        {
            var psi = new ProcessStartInfo { UseShellExecute = false, CreateNoWindow = true };
            if (Platform.IsWindows)
            {
                psi.FileName = "cmd";
                psi.ArgumentList.Add("/c");
                psi.ArgumentList.Add("start");
                psi.ArgumentList.Add("");    // start's first argument is the window title; leave it empty
                psi.ArgumentList.Add(url);
            }
            else if (Platform.IsMacOs)
            {
                psi.FileName = "open";
                psi.ArgumentList.Add(url);
            }
            else
            {
                psi.FileName = "xdg-open";
                psi.ArgumentList.Add(url);
            }
            Process.Start(psi);
        }
        catch { /* Silent: the URL has already been printed to the console and the user can open it manually */ }
    }

    // ================================================================= Helpers

    private sealed class WebBadRequest : Exception
    {
        public WebBadRequest(string message) : base(message) { }
    }

    private static bool IsLoopback(IPEndPoint? ep)
    {
        try { return ep != null && IPAddress.IsLoopback(ep.Address); }
        catch { return false; }
    }

    /// <summary>Path / identifier safety check: rejects empty, overly long, .. and path separators (every parameter from JSON and the query string must pass this).</summary>
    private static bool SafeToken(string s)
    {
        if (string.IsNullOrWhiteSpace(s) || s.Length > 96) return false;
        if (s.Contains("..") || s.Contains('/') || s.Contains('\\')) return false;
        if (s.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return false;
        return true;
    }

    private static string CurrentLang()
    {
        var c = ConfigFile.GetString(_gameRoot, "lang");
        return string.IsNullOrWhiteSpace(c) ? Lang.Current : c!;
    }

    private static List<ModEntry> ScanAll() =>
        Mods.ScanMods(Paths.ModsRoot(_gameRoot), "root", includeDisabled: true, allChapters: true);

    /// <summary>Deploy targets for the web UI (aligned with builder's AllChapters; "all" is expanded serially by DeployAll).</summary>
    private static readonly string[] DeployTargets = { "root", "chapter1", "chapter2", "chapter3", "chapter4", "chapter5", "all" };

    private sealed class ModGroup
    {
        public string Id = "";
        public List<ModEntry> Leaves = new();
    }

    /// <summary>Aggregate leaves by mod Id (WEB-01): /api/status, /api/mods and toggle share the same convention.</summary>
    private static List<ModGroup> GroupMods(IEnumerable<ModEntry> leaves) =>
        leaves.Where(m => !string.IsNullOrWhiteSpace(m.Id))
            .GroupBy(m => m.Id, StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .Select(g => new ModGroup { Id = g.First().Id, Leaves = g.ToList() })
            .ToList();

    private static int ChapterOrder(string chapter)
    {
        if (string.Equals(chapter, "root", StringComparison.OrdinalIgnoreCase)) return 0;
        if (string.Equals(chapter, "all", StringComparison.OrdinalIgnoreCase)) return 99;
        if (chapter.StartsWith("chapter", StringComparison.OrdinalIgnoreCase) &&
            int.TryParse(chapter.Substring("chapter".Length), out var n)) return n;
        return 50;
    }

    /// <summary>GET /api/chapters: official deployable targets + user-registered external chapters (external chapters cannot be deploy targets, deployable=false).</summary>
    private static JsonArray BuildChapterArray()
    {
        var arr = new JsonArray();
        foreach (var c in DeployTargets)
            arr.Add(new JsonObject
            {
                ["id"] = c,
                ["name"] = c,
                ["kind"] = c == "root" ? "root" : c == "all" ? "all" : "official",
                ["deployable"] = true
            });
        try
        {
            foreach (var ext in Chapters.LoadExternalList(_gameRoot))
            {
                if (!ext.TryGetValue("exe", out var exe) || string.IsNullOrWhiteSpace(exe) || !File.Exists(exe)) continue;
                var id = ext.TryGetValue("id", out var iv) && iv.Length > 0
                    ? iv
                    : "external:" + Path.GetFileNameWithoutExtension(exe).ToLowerInvariant();
                if (DeployTargets.Contains(id, StringComparer.OrdinalIgnoreCase)) continue;
                var name = ext.TryGetValue("name", out var nv) && nv.Length > 0
                    ? nv
                    : Path.GetFileNameWithoutExtension(exe);
                arr.Add(new JsonObject
                {
                    ["id"] = id,
                    ["name"] = name,
                    ["kind"] = "external",
                    ["deployable"] = false
                });
            }
        }
        catch { /* A broken external chapter list does not affect the official chapter table */ }
        return arr;
    }

    /// <summary>favicon: serve tools/icon.ico when available, otherwise return 204 (WEB-07: the browser no longer reports 404).</summary>
    private static void ServeFavicon(HttpListenerContext ctx)
    {
        try
        {
            var icon = Path.Combine(Paths.NeutraledRoot(_gameRoot), "tools", "icon.ico");
            if (File.Exists(icon))
            {
                var bytes = File.ReadAllBytes(icon);
                ctx.Response.StatusCode = 200;
                ctx.Response.ContentType = "image/x-icon";
                ctx.Response.Headers["Cache-Control"] = "no-store";
                ctx.Response.ContentLength64 = bytes.Length;
                if (!HeadOnly(ctx)) ctx.Response.OutputStream.Write(bytes, 0, bytes.Length);
                ctx.Response.Close();
                return;
            }
            ctx.Response.StatusCode = 204;
            ctx.Response.Headers["Cache-Control"] = "no-store";
            ctx.Response.Close();
        }
        catch { try { ctx.Response.Abort(); } catch { } }
    }

    /// <summary>Read the POST body (1 MB limit); oversize / non-JSON-object bodies always raise WebBadRequest (→ 400).</summary>
    private static JsonObject ReadBody(HttpListenerRequest req)
    {
        if (!req.HasEntityBody) return new JsonObject();
        if (req.ContentLength64 > MaxBody) throw new WebBadRequest(L("请求体超过 1 MB 上限"));
        using var ms = new MemoryStream();
        var buf = new byte[8192];
        int n;
        while ((n = req.InputStream.Read(buf, 0, buf.Length)) > 0)
        {
            if (ms.Length + n > MaxBody) throw new WebBadRequest(L("请求体超过 1 MB 上限"));
            ms.Write(buf, 0, n);
        }
        var text = Encoding.UTF8.GetString(ms.ToArray()).Trim();
        if (text.Length == 0) return new JsonObject();
        JsonNode? node;
        try { node = JsonNode.Parse(text); }
        catch (Exception ex) { throw new WebBadRequest(L("请求体不是合法 JSON: {0}", ex.Message)); }
        return node as JsonObject ?? throw new WebBadRequest(L("请求体不是 JSON 对象"));
    }

    private static void Json(HttpListenerContext ctx, int status, JsonNode body)
        => WriteText(ctx, status, "application/json; charset=utf-8", body.ToJsonString(Paths.Json));

    private static void WriteText(HttpListenerContext ctx, int status, string contentType, string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        ctx.Response.StatusCode = status;
        ctx.Response.ContentType = contentType;
        ctx.Response.Headers["Cache-Control"] = "no-store";
        ctx.Response.ContentLength64 = bytes.Length;
        if (!HeadOnly(ctx)) ctx.Response.OutputStream.Write(bytes, 0, bytes.Length);
        ctx.Response.Close();
    }

    /// <summary>HEAD request: send headers only, no body.</summary>
    private static bool HeadOnly(HttpListenerContext ctx)
        => string.Equals(ctx.Request.HttpMethod, "HEAD", StringComparison.OrdinalIgnoreCase);

    private static void Fail(HttpListenerContext ctx, int status, string message)
    {
        try { Json(ctx, status, new JsonObject { ["ok"] = false, ["error"] = message }); }
        catch { try { ctx.Response.Abort(); } catch { } }
    }

    /// <summary>Add "queried language" and "baseline language zh" to the web coverage report.</summary>
    private static string CoverageReportForCode(string report, string code)
    {
        if (string.IsNullOrEmpty(report)) return report;
        var text = report
            .Replace("===== 语言覆盖率 =====", "===== 语言覆盖率（查询语言 " + code + "；基准语言 zh）=====")
            .Replace("（api/ 的 zh 表）", "（游戏内基准语言 zh）");
        // "Total entries: N (current language xx)" reflects only the UI language and is easily confused with ?code= → spell it out as queried language + baseline language.
        text = System.Text.RegularExpressions.Regex.Replace(text,
            "（当前语言 [^）]*）", "（查询语言 " + code + "；基准语言 zh）");
        return text;
    }

    /// <summary>Convert a DTO to a JsonObject (using the repo's shared serializer options; non-ASCII is not escaped).</summary>
    private static JsonObject Obj(object? dto)
    {
        if (dto == null) return new JsonObject();
        try { return JsonSerializer.SerializeToNode(dto, Paths.Json) as JsonObject ?? new JsonObject(); }
        catch { return new JsonObject(); }
    }

    /// <summary>Look up a value by name (exact match first, then case-insensitive).
    /// Why both naming styles are tolerated: a DTO implemented in parallel may use Id or id -- the serialized key names are not fully controllable,
    /// so both are accepted here and the web UI always gets the lowercase keys defined by SPEC §3.7.</summary>
    private static JsonNode? Pick(JsonObject o, params string[] names)
    {
        foreach (var n in names)
        {
            if (o.TryGetPropertyValue(n, out var v)) return v?.DeepClone();
            foreach (var kv in o)
                if (string.Equals(kv.Key, n, StringComparison.OrdinalIgnoreCase)) return kv.Value?.DeepClone();
        }
        return null;
    }

    private static string Str(JsonObject o, params string[] names) => Pick(o, names)?.ToString() ?? "";

    private static long Long(JsonObject o, params string[] names)
    {
        var n = Pick(o, names);
        if (n == null) return 0;
        try { return n.GetValue<long>(); } catch { /* It may be a string; try again below */ }
        return long.TryParse(n.ToString(), out var v) ? v : 0;
    }

    private static bool Flag(JsonObject o, params string[] names)
    {
        var n = Pick(o, names);
        if (n == null) return false;
        try { return n.GetValue<bool>(); } catch { /* Fall back to the string form */ }
        var s = n.ToString();
        return s.Equals("true", StringComparison.OrdinalIgnoreCase) || s == "1";
    }

    /// <summary>Temporarily take over Console output to capture the return value of "print-style" modules (LangPacks.Coverage's contract is to print).
    /// Console.SetOut is process-wide global state -- it must be locked and restored in try/finally, or other threads' output will be lost.</summary>
    private static string CaptureConsole(Func<int> action, out int result)
    {
        lock (ConsoleGate)
        {
            var old = Console.Out;
            var sw = new StringWriter();
            try
            {
                Console.SetOut(sw);
                result = action();
            }
            finally { Console.SetOut(old); }
            return sw.ToString();
        }
    }
}
