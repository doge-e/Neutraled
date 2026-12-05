using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Text.Json.Nodes;
using static Neutraled.Builder.Lang;

namespace Neutraled.Builder;

/// <summary>C# DLL plugin host (the PluginHost half of SPEC §3.5).
///
/// Isolation model: one **unloadable** AssemblyLoadContext per plugin (isCollectible: true) + AssemblyDependencyResolver.
/// If a single plugin's load / init / hook throws → only that plugin is recorded as failed; the main program and other plugins keep going
/// (plugins are the least controllable third-party code; they must never be allowed to crash the builder).
///
/// Three measured lessons, written here so later maintainers do not hit them again:
///   1) **Host assemblies must resolve back to the main program's copy.** Plugin directories often contain "a handy copy of ntl-gui.exe",
///      and if the resolver resolved by directory, INeutraledPlugin would exist as **two types** → the cast fails silently (reporting "no type implementing the interface").
///      So in Resolving, host assembly names short-circuit straight to typeof(PluginHost).Assembly.
///   2) **SetResult must be cleared before every call.** A plugin's Reason being "whatever the previous call wrote" is a cross-talk bug
///      that prints the previous reason as this call's reason when return is non-zero, leading to misdiagnosis during troubleshooting.
///   3) A hook exception ≠ a veto: after logging the exception, **continue** to the next plugin (a veto can only be expressed by a non-zero return).</summary>
public static class PluginHost
{
    private sealed class Active
    {
        public string Id = "";
        public PluginManifest Manifest = new();
        public INeutraledPlugin Instance = null!;
        public PluginContext Ctx = null!;
        public AssemblyLoadContext? Alc;
    }

    private static readonly List<Active> _active = new();
    private static readonly List<string> _hookLog = new();
    private static readonly object _gate = new();
    private static bool _loaded;

    /// <summary>Cap on hook call log entries (long runs do not grow memory; only the most recent entries are kept).</summary>
    private const int HookLogLimit = 1000;

    /// <summary>Whether the host has finished loading (Load ran and Unload has not). **Note**: it is also true with no plugins — it describes the host's intent, not the plugin count.</summary>
    public static bool IsLoaded { get { lock (_gate) return _loaded; } }

    /// <summary>Hook log for debugging (printed by --plugin-hooks). Returns a **snapshot**, so the caller's iteration cannot be mutated by hook threads.</summary>
    public static List<string> HookLog { get { lock (_gate) return new List<string>(_hookLog); } }

    /// <summary>Loaded plugin instances (snapshot). Editor extensions use this to find plugins that also
    /// implement IEditorPlugin; unloading is still owned by Load/Unload and must not be done per-instance.</summary>
    public static IReadOnlyList<INeutraledPlugin> ActivePlugins
    {
        get { lock (_gate) return _active.Select(a => a.Instance).ToList(); }
    }

    // ---------------------------------------------------------------- Load / unload

    /// <summary>Loads all enabled plugins. Returns 0 = all ready (including "there are no plugins") / 1 = some plugin failed to load.</summary>
    public static int Load(string gameRoot)
    {
        Unload();
        lock (_gate) _hookLog.Clear();   // The hook log resets per "this load": what --plugin-hooks prints is exactly the record registered/triggered during this load

        var entries = Plugins.List(gameRoot);
        if (entries.Count == 0) { lock (_gate) _loaded = true; return 0; }   // No plugins: return quietly without any noise

        Paths.Log(L("===== 插件加载 ====="));
        var order = OrderByDeps(entries);
        var loadedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var failed = 0;

        lock (_gate)
        {
            foreach (var e in order)
            {
                if (!string.Equals(e.State, PluginStates.Enabled, StringComparison.Ordinal))
                {
                    if (e.State == PluginStates.Broken)
                    {
                        failed++;
                        Paths.Log(L("  [跳过] {0}: 清单损坏（{1}）", e.Id, string.Join("；", e.Diagnostics)));
                    }
                    else if (e.State == PluginStates.Installed)
                    {
                        failed++;
                        Paths.Log(L("  [跳过] {0}: 缺少入口程序集", e.Id));
                    }
                    continue;   // disabled / local-only: the user's own choice and a manual directory; skip quietly
                }

                var missing = (e.Manifest?.Requires ?? new List<string>())
                    .Select(r => (r ?? "").Trim())
                    .Where(r => r.Length > 0 && !loadedIds.Contains(r))
                    .ToList();
                if (missing.Count > 0)
                {
                    failed++;
                    Paths.Log(L("[插件 {0}] 缺少依赖插件: {1}（跳过加载）", e.Id, string.Join(", ", missing)));
                    continue;
                }

                var clash = (e.Manifest?.Conflicts ?? new List<string>())
                    .Select(c => (c ?? "").Trim())
                    .Where(c => c.Length > 0 && loadedIds.Contains(c))
                    .ToList();
                if (clash.Count > 0)
                {
                    failed++;
                    Paths.Log(L("[插件 {0}] 与已加载插件冲突: {1}（跳过加载）", e.Id, string.Join(", ", clash)));
                    continue;
                }

                if (TryLoadOne(gameRoot, e, out var why)) loadedIds.Add(e.Id);
                else { failed++; Paths.Log(why); }
            }
            _loaded = true;
        }

        Paths.Log(L("  已加载 {0} 个插件", loadedIds.Count));
        if (failed > 0) Paths.Log(L("  有 {0} 个插件未加载（原因见上面各行）", failed));
        return failed == 0 ? 0 : 1;
    }

    /// <summary>Unloads all plugins (OnShutdown one by one → unload the collectible contexts). Safe to call repeatedly.</summary>
    public static void Unload()
    {
        List<Active> snapshot;
        lock (_gate)
        {
            if (_active.Count == 0) { _loaded = false; return; }
            snapshot = new List<Active>(_active);
            _active.Clear();
            _loaded = false;
        }

        // Shut down in reverse order: later-loaded plugins may depend on earlier-loaded ones
        for (var i = snapshot.Count - 1; i >= 0; i--)
        {
            var a = snapshot[i];
            try { a.Instance.OnShutdown(a.Ctx); }
            catch (Exception ex) { Paths.Log(L("[插件 {0}] 关闭失败: {1}", a.Id, ex.Message)); }
        }
        foreach (var a in snapshot)
        {
            try { a.Alc?.Unload(); } catch (Exception ex) { Paths.Log(L("[插件 {0}] 卸载上下文失败: {1}", a.Id, ex.Message)); }
        }
    }

    /// <summary>Loads a single plugin (the caller must already hold _gate). On failure, why is a complete line that can be printed directly.</summary>
    private static bool TryLoadOne(string gameRoot, PluginEntry e, out string why)
    {
        why = "";
        var m = e.Manifest ?? new PluginManifest();
        var rel = (m.Entry ?? "").Trim().Replace('\\', '/');
        var entryPath = Path.GetFullPath(Path.Combine(e.Dir, rel.Replace('/', Path.DirectorySeparatorChar)));
        if (!Plugins.IsUnder(Path.GetFullPath(e.Dir), entryPath) || !File.Exists(entryPath))
        {
            why = L("[插件 {0}] 入口程序集不存在: {1}", e.Id, m.Entry);
            return false;
        }

        AssemblyLoadContext? alc = null;
        try
        {
            alc = new AssemblyLoadContext("ntl-plugin-" + e.Id + "-" + Guid.NewGuid().ToString("N")[..6], isCollectible: true);

            AssemblyDependencyResolver? resolver = null;
            try { resolver = new AssemblyDependencyResolver(entryPath); } catch { resolver = null; }

            var hostAsm = typeof(PluginHost).Assembly;
            var hostName = hostAsm.GetName().Name;
            alc.Resolving += (ctx, name) =>
            {
                // ★ Lesson 1: always reuse the main program's copy of host assemblies; otherwise the interface type exists twice → the cast fails
                if (string.Equals(name.Name, hostName, StringComparison.OrdinalIgnoreCase)) return hostAsm;
                var p = resolver?.ResolveAssemblyToPath(name);
                return p != null && File.Exists(p) ? ctx.LoadFromAssemblyPath(p) : null;
            };
            if (resolver != null)
            {
                alc.ResolvingUnmanagedDll += (_, name) =>
                {
                    var p = resolver.ResolveUnmanagedDllToPath(name);
                    return p != null && File.Exists(p) ? NativeLibrary.Load(p) : IntPtr.Zero;
                };
            }

            var asm = alc.LoadFromAssemblyPath(entryPath);
            var type = FindPluginType(asm, m.Type);
            if (type == null)
            {
                why = string.IsNullOrWhiteSpace(m.Type)
                    ? L("[插件 {0}] 找不到实现 INeutraledPlugin 的类型", e.Id)
                    : L("[插件 {0}] 找不到实现 INeutraledPlugin 的类型: {1}", e.Id, m.Type.Trim());
                TryUnload(alc, e.Id);
                return false;
            }
            if (Activator.CreateInstance(type) is not INeutraledPlugin inst)
            {
                why = L("[插件 {0}] 无法实例化 {1}（需要公开的无参构造函数）", e.Id, type.FullName ?? type.Name);
                TryUnload(alc, e.Id);
                return false;
            }

            var ctx = new PluginContext(gameRoot, e.Dir, m, e.Id);
            try { inst.OnInit(ctx); }
            catch (Exception ex)
            {
                why = L("[插件 {0}] 初始化失败: {1}", e.Id, ex.Message);
                TryUnload(alc, e.Id);
                return false;
            }

            _active.Add(new Active { Id = e.Id, Manifest = m, Instance = inst, Ctx = ctx, Alc = alc });
            Paths.Log(L("  [加载] {0} {1}（权限 {2} 项）", e.Id, string.IsNullOrWhiteSpace(m.Version) ? "-" : m.Version, m.Permissions.Count));
            RegisterHooks(e.Id, inst);
            return true;
        }
        catch (Exception ex)
        {
            why = L("[插件 {0}] 加载失败: {1}", e.Id, ex.Message);
            TryUnload(alc, e.Id);
            return false;
        }
    }

    private static void TryUnload(AssemblyLoadContext? alc, string id)
    {
        try { alc?.Unload(); }
        catch (Exception ex) { Paths.Log(L("[插件 {0}] 卸载上下文失败: {1}", id, ex.Message)); }
    }

    /// <summary>Finds the entry type: if the manifest gives a type, take exactly that (and it must implement the interface); otherwise take the first non-abstract implementation.</summary>
    private static Type? FindPluginType(Assembly asm, string? typeName)
    {
        if (!string.IsNullOrWhiteSpace(typeName))
        {
            var t = asm.GetType(typeName.Trim(), throwOnError: false, ignoreCase: false);
            return t != null && typeof(INeutraledPlugin).IsAssignableFrom(t) ? t : null;
        }
        foreach (var t in asm.GetTypes())
        {
            if (t.IsAbstract || t.IsInterface) continue;
            if (typeof(INeutraledPlugin).IsAssignableFrom(t)) return t;
        }
        return null;
    }

    /// <summary>Dependency topological sort (a DFS implementation of a Kahn variant); cycles only produce a warning, and plugins inside a cycle load in directory order.</summary>
    private static List<PluginEntry> OrderByDeps(List<PluginEntry> entries)
    {
        var byId = new Dictionary<string, PluginEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in entries) byId[e.Id] = e;

        var result = new List<PluginEntry>();
        var state = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);   // 1 = being sorted, 2 = already emitted
        var cyclic = new List<string>();

        void Visit(PluginEntry e)
        {
            if (state.TryGetValue(e.Id, out var s))
            {
                if (s == 1) cyclic.Add(e.Id);   // Reaching itself / an ancestor = cycle
                return;
            }
            state[e.Id] = 1;
            foreach (var req in e.Manifest?.Requires ?? new List<string>())
            {
                var dep = (req ?? "").Trim();
                if (dep.Length > 0 && byId.TryGetValue(dep, out var d)) Visit(d);
            }
            state[e.Id] = 2;
            result.Add(e);
        }

        foreach (var e in entries) Visit(e);
        if (cyclic.Count > 0) Paths.Log(L("  依赖顺序有环，环内插件按目录顺序加载: {0}", string.Join(", ", cyclic)));
        return result;
    }

    // ---------------------------------------------------------------- Hooks

    /// <summary>Fires a hook: calls in dependency / directory order; if any plugin returns non-zero → stop immediately and return that value (the reason was written by its SetResult).
    /// Unknown hook, no plugins, host not loaded → return 0 quietly.</summary>
    public static int Fire(string hook, string? payloadJson = null)
    {
        if (string.IsNullOrWhiteSpace(hook)) return 0;
        if (!PluginHooks.IsKnown(hook)) return 0;      // An unknown hook is not an error

        lock (_gate)
        {
            if (_active.Count == 0) return 0;
            foreach (var a in _active)
            {
                a.Ctx.Data = payloadJson;
                a.Ctx.ClearResult();                       // ★ Lesson 2: clear the previous reason to avoid cross-talk
                var sw = System.Diagnostics.Stopwatch.StartNew();
                int rc;
                try { rc = a.Instance.OnHook(hook, a.Ctx); }
                catch (Exception ex)
                {
                    sw.Stop();
                    // ★ Lesson 3: exception ≠ veto → log and continue (a veto can only be expressed by a non-zero return)
                    Paths.Log(L("[插件 {0}] 钩子异常: {1}", a.Id, ex.Message));
                    HookRow(hook, "ERR", a.Id, sw.ElapsedMilliseconds, ex.Message);
                    continue;
                }
                sw.Stop();
                HookRow(hook, rc.ToString(), a.Id, sw.ElapsedMilliseconds, rc == 0 ? "" : a.Ctx.ResultText);
                if (rc == 0) continue;

                var reason = (a.Ctx.ResultText ?? "").Trim();
                if (reason.Length == 0) Paths.Log(L("[插件 {0}] 否决了 {1}（返回 {2}）", a.Id, hook, rc));
                else Paths.Log(L("[插件 {0}] 否决了 {1}（返回 {2}）: {3}", a.Id, hook, rc, reason));
                return rc;
            }
            return 0;
        }
    }

    /// <summary>One line of the hook log (**tab-separated data**, not put into i18n tables: the machine check of --plugin-hooks relies on it).</summary>
    private static void HookRow(string hook, string rc, string id, long ms, string? note)
    {
        if (_hookLog.Count >= HookLogLimit) _hookLog.RemoveRange(0, _hookLog.Count - HookLogLimit + 1);
        _hookLog.Add((note ?? "").Length == 0
            ? $"{hook}\t{rc}\t{id}\t{ms}ms"
            : $"{hook}\t{rc}\t{id}\t{ms}ms\t{note}");
    }

    /// <summary>Registers the hooks a plugin **declares** (one line per plugin; the column format differs from HookRow, so machine checks cannot confuse them):
    ///   register TAB &lt;plugin id&gt; TAB &lt;hook names, comma-separated&gt;
    /// Why it is needed: HookLog originally wrote only on Fire, so "plugin loaded successfully" and "the hook list is empty" were
    /// indistinguishable in the --plugin-hooks output (it was always 0 lines when no action triggered a hook). Plugins deriving from PluginBase (or implementing
    /// IHookDeclaringPlugin themselves) leave their hook list here; undeclared hooks are still passed to OnHook.</summary>
    private static void RegisterHooks(string id, INeutraledPlugin inst)
    {
        if (inst is not IHookDeclaringPlugin dp) return;
        var hooks = new List<string>();
        foreach (var raw in dp.DeclaredHooks ?? Array.Empty<string>())
        {
            var h = (raw ?? "").Trim();
            if (!PluginHooks.IsKnown(h) || hooks.Contains(h, StringComparer.Ordinal)) continue;
            hooks.Add(h);
        }
        if (hooks.Count == 0) return;
        if (_hookLog.Count >= HookLogLimit) _hookLog.RemoveRange(0, _hookLog.Count - HookLogLimit + 1);
        _hookLog.Add("register\t" + id + "\t" + string.Join(",", hooks));
    }

    /// <summary>Prints the plugin counts (for the self-check output after --plugin-load; quiet when there are no plugins).</summary>
    public static void PrintStatus()
    {
        if (!IsLoaded) { Paths.Log(L("插件宿主尚未加载")); return; }
        List<string> ids;
        lock (_gate) ids = _active.Select(a => a.Id).ToList();
        Paths.Log(ids.Count == 0 ? L("没有已加载的插件") : L("已加载插件: {0}", string.Join(", ", ids)));
    }
}

/// <summary>Host implementation of IPluginContext. Sensitive capabilities (config read/write) are really permission-checked **at the call site**:
/// not declared → prints [plugin &lt;id&gt;] missing permission &lt;perm&gt;, denied, then refuses the service (reads return null, writes do not hit disk).</summary>
internal sealed class PluginContext : IPluginContext
{
    private readonly string _gameRoot;

    public PluginContext(string gameRoot, string pluginDir, PluginManifest manifest, string id)
    {
        _gameRoot = gameRoot;
        PluginDir = pluginDir;
        Manifest = manifest;
        Id = id;
    }

    public string Id { get; }
    public PluginManifest Manifest { get; }

    public string GameRoot => _gameRoot;
    public string NeutraledRoot => Paths.NeutraledRoot(_gameRoot);
    public string PluginDir { get; }
    public IReadOnlyList<string> Permissions => Manifest.Permissions;
    public string Language => Lang.Current;

    /// <summary>Current hook payload (JSON text). Null during OnInit/OnShutdown.</summary>
    public string? Data { get; internal set; }

    /// <summary>The reason the plugin last wrote via SetResult (Fire prints it when the plugin vetoes).</summary>
    public string ResultText { get; private set; } = "";

    public void SetResult(string json) => ResultText = json ?? "";

    /// <summary>Cleared before every hook call (so the previous round's reason does not carry over).</summary>
    internal void ClearResult() => ResultText = "";

    public void Log(string message) => Paths.Log(L("[插件 {0}]", Id) + " " + (message ?? ""));

    public void Warn(string message) => Paths.Log(L("[插件 {0}] [警告] {1}", Id, message ?? ""));

    /// <summary>Permission self-check (plugins should also check it first in OnInit). "*" means full rights; comparison is case-insensitive.</summary>
    public bool HasPermission(string perm)
    {
        if (string.IsNullOrWhiteSpace(perm)) return true;
        var p = perm.Trim();
        foreach (var d in Permissions)
        {
            var t = (d ?? "").Trim();
            if (t.Length == 0) continue;
            if (t == "*") return true;
            if (string.Equals(t, p, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    /// <summary>Reads config: requires files.read (files.write also passes — write implies read). Not declared → deny and print.</summary>
    public string? ReadConfig(string key)
    {
        if (string.IsNullOrWhiteSpace(key)) return null;
        if (!HasPermission(PluginPermissions.FilesRead) && !HasPermission(PluginPermissions.FilesWrite))
        {
            Deny(PluginPermissions.FilesRead);
            return null;
        }
        try { return ConfigFile.GetString(_gameRoot, key.Trim()); }
        catch (Exception ex) { Warn(L("读配置失败: {0}", ex.Message)); return null; }
    }

    /// <summary>Writes config: requires files.write. Not declared → deny and print (value=null means delete the key).</summary>
    public void WriteConfig(string key, string? value)
    {
        if (string.IsNullOrWhiteSpace(key)) return;
        if (!HasPermission(PluginPermissions.FilesWrite)) { Deny(PluginPermissions.FilesWrite); return; }
        try { ConfigFile.Set(_gameRoot, key.Trim(), value == null ? null : JsonValue.Create(value)); }
        catch (Exception ex) { Warn(L("写配置失败: {0}", ex.Message)); }
    }

    private void Deny(string perm) => Paths.Log(L("[插件 {0}] 缺少权限 {1}，已拒绝", Id, perm));
}
