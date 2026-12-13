namespace Neutraled.Builder;

/// <summary>Counts are per transition. Isolated module faults remain observable even when other
/// independent modules can continue running.</summary>
public sealed record RuntimeTransition(int Succeeded, int Faulted);

/// <summary>
/// Detached production host for registered, installed NTLMOD modules. Session state is single-use.
/// All entry points are synchronous and fail fast on concurrent calls. Module callbacks are trusted
/// in-process code, never read from the package or passed a raw game handle.
/// </summary>
public sealed class RuntimeHost : IDisposable
{
    internal const int MaxMods = 256;
    private const int MaxDiagnostics = 256;
    private readonly object _gate = new();
    private readonly Dictionary<string, RuntimeModulePlan> _plans = new(StringComparer.Ordinal);
    private readonly Dictionary<string, RuntimeModContext> _contexts = new(StringComparer.Ordinal);
    private readonly List<RuntimeModContext> _order = [];
    private readonly Queue<RuntimeDiagnostic> _diagnostics = [];
    private readonly Dictionary<NlsLanguage, Func<IRuntimeAdapter>> _adapters = [];
    private volatile RuntimeState _state = RuntimeState.Created;
    private bool _transition;
    internal readonly RuntimeEvents Events = new();
    internal readonly string Root;
    internal readonly int ReadLimit;
    public RuntimeState State => _state;
    public RuntimeSession Session { get; } = new(Guid.NewGuid(), RuntimeManifestLoader.PlatformId,
        Paths.ProductVersion(), RuntimeApi.Current);

    public RuntimeHost(string workspaceRoot, int readLimitBytes = 4 * 1024 * 1024)
    {
        Root = NtlmodWorkspacePaths.NormalizeRoot(workspaceRoot)
            ?? throw new ArgumentException("An explicit Workspace path is required.", nameof(workspaceRoot));
        if (readLimitBytes is <= 0 or > 64 * 1024 * 1024)
            throw new ArgumentOutOfRangeException(nameof(readLimitBytes));
        ReadLimit = readLimitBytes;
    }

    public IReadOnlyList<RuntimeDiagnostic> Diagnostics
    {
        get { lock (_diagnostics) return _diagnostics.ToArray(); }
    }

    internal void Report(RuntimeDiagnostic item)
    {
        lock (_diagnostics)
        {
            if (_diagnostics.Count == MaxDiagnostics) _diagnostics.Dequeue();
            _diagnostics.Enqueue(item);
        }
    }

    internal RuntimeResult<T> Run<T>(string stage, string? modId, Func<T> action, bool fatal = false)
    {
        if (!Monitor.TryEnter(_gate)) return new(default, new("RT-BUSY", modId, stage, false));
        try
        {
            try { return new(action(), null); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // A rejected lifecycle request must not destroy an otherwise healthy session.
                bool abort = fatal && _transition && stage is "initialize" or "activate";
                var diagnostic = ex is RuntimeRejection rejected ? rejected.Diagnostic(abort)
                    : new RuntimeDiagnostic("RT-HOST-ERROR", modId, stage, abort, ex.GetType().Name);
                Report(diagnostic);
                if (abort)
                {
                    _state = RuntimeState.Faulted;
                    Shutdown();
                }
                return new(default, diagnostic);
            }
        }
        finally { Monitor.Exit(_gate); }
    }

    private RuntimeResult<T> Transition<T>(string stage, RuntimeState required, Func<T> action)
    {
        if (!Monitor.TryEnter(_gate)) return new(default, new("RT-BUSY", null, stage, false));
        try
        {
            if (_transition || _state != required)
                return new(default, new("RT-STATE", null, stage, false));
            _transition = true;
            try { return Run(stage, null, action, fatal: true); }
            finally { _transition = false; }
        }
        finally { Monitor.Exit(_gate); }
    }

    public RuntimeResult<IReadOnlyList<RuntimeModInfo>> Query() =>
        Run<IReadOnlyList<RuntimeModInfo>>("query", null, () => _order.Select(c =>
            new RuntimeModInfo(c.ModId, c.Version, NtlmodManifestFormat.CurrentVersion, c.State)).ToArray());

    public RuntimeResult<bool> Register(RuntimeRegistration registration,
        RuntimeCapability allowed = RuntimeCapability.None) => Transition("register", RuntimeState.Created, () =>
    {
        if (registration is null || !NtlmodManifestSemantics.IsValidModId(registration.ModId))
            throw new RuntimeRejection("RT-REGISTRATION-INVALID", "register");
        var id = registration.ModId;
        if (_plans.Count >= MaxMods || !NtlmodSemVer.TryParse(registration.Version, out _, out _) ||
            (registration.Requested & ~RuntimeApi.Supported) != 0 || (allowed & ~RuntimeApi.Supported) != 0)
            throw new RuntimeRejection("RT-REGISTRATION-INVALID", "register", id);
        if (_plans.ContainsKey(id) || registration.Module != null &&
            _plans.Values.Any(p => ReferenceEquals(p.Registration.Module, registration.Module)))
            throw new RuntimeRejection("RT-REGISTRATION-DUPLICATE", "register", id);
        var bindings = registration.LanguageUnits?.Take(RuntimeLanguageLoader.MaxUnits + 1).ToArray() ?? [];
        if (bindings.Length > RuntimeLanguageLoader.MaxUnits ||
            bindings.Any(b => b is null || string.IsNullOrEmpty(b.UnitPath) || b.UnitPath.Length > 512 ||
                b.IrPath is { Length: > 512 } || b.Language is null or { Length: > 32 }))
            throw new RuntimeRejection("RT-UNIT-INVALID", "register", id);
        _plans.Add(id, new(registration with { LanguageUnits = bindings }, allowed & registration.Requested));
        return true;
    });

    public RuntimeResult<bool> RegisterAdapter(NlsLanguage language, Func<IRuntimeAdapter> factory) =>
        Transition("adapter-register", RuntimeState.Created, () =>
        {
            if (!Enum.IsDefined(language) || factory == null || !_adapters.TryAdd(language, factory))
                throw new RuntimeRejection("RT-ADAPTER-INVALID", "adapter-register");
            return true;
        });

    internal IRuntimeAdapter CreateAdapter(string modId, NlsLanguage language)
    {
        if (!_adapters.TryGetValue(language, out var factory))
            throw new RuntimeRejection("RT-ADAPTER-UNSUPPORTED", "adapter", modId);
        var adapter = factory();
        if (adapter == null || _order.Any(c => c.Owns(adapter)))
            throw new RuntimeRejection("RT-ADAPTER-INVALID", "adapter", modId);
        try
        {
            if (adapter.Language != language)
                throw new RuntimeRejection("RT-ADAPTER-INVALID", "adapter", modId);
            return adapter;
        }
        catch { adapter.Dispose(); throw; }
    }

    public RuntimeResult<RuntimeTransition> Initialize() => Transition("initialize", RuntimeState.Created, () =>
    {
        _state = RuntimeState.Initializing;
        var snapshot = RuntimeManifestLoader.Load(Root, _plans, ReadLimit, Report);
        foreach (var (id, data) in snapshot)
        {
            var context = new RuntimeModContext(this, _plans[id], data);
            _contexts.Add(id, context);
            _order.Add(context);
            if (data.Dependencies.Any(d => !_contexts.TryGetValue(d, out var required) ||
                required.State != RuntimeState.Initialized))
                context.RejectDependency();
            else context.Start(initialize: true);
        }
        return Complete(RuntimeState.Initialized);
    });

    public RuntimeResult<RuntimeTransition> Activate() => Transition("activate", RuntimeState.Initialized, () =>
    {
        var snapshot = RuntimeManifestLoader.Load(Root, _plans, ReadLimit, Report);
        for (int i = 0; i < snapshot.Count; i++)
        {
            var (id, data) = snapshot[i];
            if (_order[i].ModId != id || !_order[i].Matches(data))
                throw new RuntimeRejection("RT-INSTALLATION-CHANGED", "activate", id);
        }
        foreach (var context in _order)
        {
            if (context.State != RuntimeState.Initialized) continue;
            if (context.Dependencies.Any(d => !_contexts.TryGetValue(d, out var required) ||
                required.State != RuntimeState.Active))
                context.RejectDependency();
            else context.Start(initialize: false);
        }
        return Complete(RuntimeState.Active);
    });

    private RuntimeTransition Complete(RuntimeState state)
    {
        int healthy = _order.Count(c => c.State == state);
        if (healthy == 0) throw new RuntimeRejection("RT-NO-HEALTHY-MODULES", "lifecycle");
        _state = state;
        return new(healthy, _order.Count - healthy);
    }

    public RuntimeResult<RuntimeDispatch> Publish(RuntimeEventId id, RuntimeEvent data) =>
        Run("dispatch", null, () =>
        {
            if (_state != RuntimeState.Active || _transition)
                throw new RuntimeRejection("RT-STATE", "dispatch");
            return Events.Publish(id, data, Report);
        });

    public RuntimeResult<bool> Deactivate(string modId) => Transition("deactivate", RuntimeState.Active, () =>
    {
        if (modId == null || !_contexts.TryGetValue(modId, out var context) || context.State != RuntimeState.Active)
            throw new RuntimeRejection("RT-STATE", "deactivate");
        if (_order.Any(c => c.State == RuntimeState.Active && c.Dependencies.Contains(modId)))
            throw new RuntimeRejection("RT-DEPENDENTS-ACTIVE", "deactivate", modId);
        if (context.Executing) throw new RuntimeRejection("RT-BUSY", "deactivate", modId);
        if (!context.Close()) throw new RuntimeRejection("RT-CLEANUP-FAILED", "deactivate", modId);
        return true;
    });

    public RuntimeResult<RuntimeTransition> Stop()
    {
        var result = Transition("stop", State, () =>
        {
            if (_state is not (RuntimeState.Created or RuntimeState.Initialized or RuntimeState.Active))
                throw new RuntimeRejection("RT-STATE", "stop");
            if (_order.Any(c => c.Executing)) throw new RuntimeRejection("RT-BUSY", "stop");
            _state = RuntimeState.Stopping;
            var summary = Shutdown();
            _state = summary.Faulted == 0 ? RuntimeState.Stopped : RuntimeState.Faulted;
            return summary;
        });
        if (result.Value is not { Faulted: > 0 }) return result;
        var failure = new RuntimeDiagnostic("RT-SHUTDOWN-FAILED", null, "stop", true);
        Report(failure);
        return new(result.Value, failure);
    }

    private RuntimeTransition Shutdown()
    {
        int ok = 0, failed = 0;
        for (int i = _order.Count - 1; i >= 0; i--)
        {
            if (_order[i].State is RuntimeState.Stopped or RuntimeState.Faulted) continue;
            if (_order[i].Close()) ok++;
            else failed++;
        }
        _adapters.Clear();
        _plans.Clear();
        _contexts.Clear();
        return new(ok, failed);
    }

    public void Dispose()
    {
        if (State is RuntimeState.Stopped or RuntimeState.Faulted) return;
        var result = Stop();
        if (!result.Ok && State is not (RuntimeState.Stopped or RuntimeState.Faulted))
            throw new InvalidOperationException(result.Error!.Code);
    }
}
