namespace Neutraled.Builder;

public sealed class RuntimeModContext
{
    private readonly RuntimeHost _host;
    private readonly RuntimeCapability _granted;
    private readonly Dictionary<NlsLanguage, IRuntimeAdapter> _adapters = [];
    private RuntimeLoadedMod? _loaded;
    private IRuntimeModule? _module;
    private volatile RuntimeState _state = RuntimeState.Created;
    private bool _initialized;
    internal bool Executing { get; private set; }
    internal string[] Dependencies { get; }
    public string ModId { get; }
    public string Version { get; }
    public RuntimeState State => _state;
    public RuntimeSession Session => _host.Session;

    internal RuntimeModContext(RuntimeHost host, RuntimeModulePlan plan, RuntimeLoadedMod data)
    {
        _host = host;
        _module = plan.Registration.Module;
        _granted = plan.Granted;
        ModId = plan.Registration.ModId;
        Version = plan.Registration.Version;
        Dependencies = data.Dependencies;
        _loaded = data;
    }

    internal bool Matches(RuntimeLoadedMod data) => _loaded == null || (
        _loaded.ReceiptDigest == data.ReceiptDigest && _loaded.ManifestDigest == data.ManifestDigest &&
        _loaded.Resources.Count == data.Resources.Count &&
        data.Resources.All(e => _loaded.Resources.TryGetValue(e.Key, out var before) && before == e.Value));

    internal void RejectDependency()
    {
        _host.Report(new("RT-DEPENDENCY-FAILED", ModId, "lifecycle", false));
        Close(true);
    }

    internal void Start(bool initialize)
    {
        try
        {
            if (initialize)
            {
                _state = RuntimeState.Initializing;
                _initialized = true;
                _module?.Initialize(this);
                _state = RuntimeState.Initialized;
            }
            else
            {
                _state = RuntimeState.Active;
                _module?.Activate();
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _host.Report(new(initialize ? "RT-INITIALIZATION-FAILED" : "RT-ACTIVATION-FAILED", ModId,
                initialize ? "initialize" : "activate", false, ex.GetType().Name));
            Close(true);
        }
    }

    internal bool Close(bool faulted = false)
    {
        _state = RuntimeState.Stopping;
        _host.Events.Revoke(this);
        void Cleanup(Action action)
        {
            try { action(); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                faulted = true;
                _host.Report(new("RT-CLEANUP-FAILED", ModId, "stop", false, ex.GetType().Name));
            }
        }
        if (_initialized && _module != null) Cleanup(_module.Stop);
        foreach (var adapter in _adapters.Values) Cleanup(adapter.Dispose);
        _adapters.Clear();
        _module = null;
        _loaded = null;
        _state = faulted ? RuntimeState.Faulted : RuntimeState.Stopped;
        return !faulted;
    }

    public bool Allows(RuntimeCapability capability) => capability != RuntimeCapability.None &&
        _state is RuntimeState.Initializing or RuntimeState.Initialized or RuntimeState.Active &&
        (_granted & capability) == capability;

    private RuntimeResult<T> Access<T>(string stage, RuntimeCapability capability, Func<T> action) =>
        _host.Run(stage, ModId, () =>
        {
            if (_loaded == null || _state is RuntimeState.Stopping or RuntimeState.Stopped or RuntimeState.Faulted)
                throw new RuntimeRejection("RT-STATE", stage, ModId);
            if (!Allows(capability))
                throw new RuntimeRejection("RT-PERMISSION-DENIED", stage, ModId);
            return action();
        });

    private RuntimeResource Find(string? modId, string? path, string? expectedKind)
    {
        if (modId != ModId) throw new RuntimeRejection("RT-PERMISSION-DENIED", "resource", ModId);
        if (!NtlmodWorkspacePaths.TryNormalizeRelative(path, out var key, out _))
            throw new RuntimeRejection("RT-RESOURCE-PATH", "resource", ModId);
        if (!_loaded!.Resources.TryGetValue(key, out var item))
            throw new RuntimeRejection("RT-RESOURCE-MISSING", "resource", ModId);
        if (expectedKind != null && item.Kind != expectedKind)
            throw new RuntimeRejection("RT-RESOURCE-TYPE", "resource", ModId);
        return item;
    }

    public RuntimeResult<RuntimeResource> Describe(string modId, string path, string? kind = null) =>
        Access("describe", RuntimeCapability.ReadResources, () => Find(modId, path, kind));

    public RuntimeResult<RuntimeResource> Describe(ResourceIdentity identity) =>
        Describe(identity.Source == ResourceSources.ForMod(ModId) ? ModId : "", identity.Name, identity.Kind);

    private byte[] ReadChecked(RuntimeResource item)
    {
        using var lease = WorkspaceCoordination.TryEnter(_host.Root)
            ?? throw new RuntimeRejection("RT-WORKSPACE-BUSY", "read", ModId);
        if (WorkspaceCoordination.Pending(_host.Root))
            throw new RuntimeRejection("RT-RECOVERY-REQUIRED", "read", ModId);
        if (RuntimeFiles.ReceiptDigest(_host.Root, ModId) != _loaded!.ReceiptDigest)
            throw new RuntimeRejection("RT-INSTALLATION-CHANGED", "read", ModId);
        return RuntimeFiles.Read(_host.Root, item, _host.ReadLimit);
    }

    public RuntimeResult<byte[]> Read(string modId, string path, string? kind = null) =>
        Access("read", RuntimeCapability.ReadResources, () => ReadChecked(Find(modId, path, kind)));

    public RuntimeResult<byte[]> Read(ResourceIdentity identity) =>
        Read(identity.Source == ResourceSources.ForMod(ModId) ? ModId : "", identity.Name, identity.Kind);

    private RuntimeLoadedUnit GetUnit(string unitId)
    {
        if (unitId == null || !_loaded!.Units.TryGetValue(unitId, out var item))
            throw new RuntimeRejection("RT-UNIT-MISSING", "unit", ModId);
        using var lease = WorkspaceCoordination.TryEnter(_host.Root)
            ?? throw new RuntimeRejection("RT-WORKSPACE-BUSY", "unit", ModId);
        ReadChecked(_loaded.Resources[item.Descriptor.UnitPath]);
        if (item.IrFile != null) ReadChecked(item.IrFile);
        return item;
    }

    public RuntimeResult<RuntimeUnit> Unit(string unitId) =>
        Access("unit", RuntimeCapability.ReadUnits, () => GetUnit(unitId).Descriptor);

    public RuntimeResult<IDisposable> Subscribe(RuntimeEventId id, Action<RuntimeEvent> handler) =>
        Access("subscribe", RuntimeCapability.Subscribe, () => _host.Events.Subscribe(this, id, handler));

    internal bool Owns(IRuntimeAdapter adapter) => _adapters.Values.Any(a => ReferenceEquals(a, adapter));

    public RuntimeResult<bool> Execute(string unitId) =>
        Access("adapter", RuntimeCapability.ReadUnits | RuntimeCapability.ExecuteUnit, () =>
        {
            if (_state != RuntimeState.Active || _host.State != RuntimeState.Active || Executing)
                throw new RuntimeRejection("RT-STATE", "adapter", ModId);
            var unit = GetUnit(unitId);
            var language = unit.Descriptor.Language;
            Executing = true;
            try
            {
                if (!_adapters.TryGetValue(language, out var adapter))
                {
                    adapter = _host.CreateAdapter(ModId, language);
                    _adapters.Add(language, adapter);
                }
                adapter.Execute(this, unit.Descriptor, NlsIrSerializer.Deserialize(unit.CanonicalIr));
                return true;
            }
            catch (Exception ex) when (ex is not (RuntimeRejection or OutOfMemoryException))
            {
                _host.Report(new("RT-ADAPTER-EXCEPTION", ModId, "adapter", false, ex.GetType().Name));
                throw new RuntimeRejection("RT-ADAPTER-FAILED", "adapter", ModId);
            }
            finally { Executing = false; }
        });
}
