using System.Text.RegularExpressions;
using Neutraled.Builder;

namespace NtlMapEdit;

/// <summary>One contained extension failure. The workspace keeps running; the Problems tab and the
/// Extensions menu show these instead of letting a plugin exception reach the UI thread.</summary>
public sealed record EditorExtensionDiagnostic(string PluginId, string Stage, string Message);

/// <summary>Read-only summary of one registered editor plugin (shown in the Extensions menu).</summary>
public sealed record EditorPluginInfo(
    string Id,
    string Name,
    string Version,
    IReadOnlyList<string> Permissions,
    int Commands,
    int Panels,
    int Inspectors,
    int ResourceProviders);

/// <summary>A command with its namespaced key (pluginId/descriptorId).</summary>
public sealed record EditorCommandInfo(string PluginId, string PluginName, string Key, EditorCommandDescriptor Descriptor);

/// <summary>A panel with its namespaced key.</summary>
public sealed record EditorPanelInfo(string PluginId, string PluginName, string Key, EditorPanelDescriptor Descriptor);

/// <summary>A provider with its namespaced key.</summary>
public sealed record EditorResourceProviderInfo(string PluginId, string PluginName, string Key, EditorResourceProviderDescriptor Descriptor);

/// <summary>
/// Task 73: editor half of the plugin system. It wraps the BCL-only IEditorPlugin contract in strict
/// validation, atomic registration, contained invocation and explicit unload. It never exposes GameData,
/// editor controls or file APIs: callbacks receive a plain snapshot and return plain text/records.
///
/// Failure policy:
///   * RegisterEditor throws  -> every contribution staged by that call is discarded (no half-registered plugin).
///   * A callback throws      -> only that command/panel/inspector/provider is affected; the failure becomes a
///                              diagnostic and the rest of the workspace keeps rendering.
///   * UnregisterEditor throws-> the plugin is still removed from the registry; a diagnostic records the failure.
/// </summary>
public sealed class EditorExtensionRegistry
{
    private static readonly Regex IdPattern = new("^[a-z0-9][a-z0-9._-]{1,63}$", RegexOptions.CultureInvariant);
    private const int MaxPanelChars = 120_000;
    private const int MaxInspectorRowsPerPlugin = 40;
    private const int MaxInspectorRows = 240;
    private const int MaxInspectorValue = 600;
    private const int MaxResourceItems = 1500;
    private const int MaxText = 300;
    private const int MaxDiagnostics = 240;

    private sealed class ActivePlugin
    {
        public IEditorPlugin Plugin = null!;
        public string Id = "";
        public string Name = "";
        public List<(string Key, EditorCommandDescriptor Descriptor)> Commands = new();
        public List<(string Key, EditorPanelDescriptor Descriptor)> Panels = new();
        public List<(string Key, EditorInspectorDescriptor Descriptor)> Inspectors = new();
        public List<(string Key, EditorResourceProviderDescriptor Descriptor)> Providers = new();
    }

    private readonly object _gate = new();
    private readonly List<ActivePlugin> _plugins = new();
    private readonly List<EditorExtensionDiagnostic> _diagnostics = new();

    public IReadOnlyList<EditorPluginInfo> Plugins
    {
        get
        {
            lock (_gate)
                return _plugins.Select(p => new EditorPluginInfo(
                    p.Id, p.Name, p.Plugin.EditorVersion ?? "", p.Plugin.EditorPermissions ?? Array.Empty<string>(),
                    p.Commands.Count, p.Panels.Count, p.Inspectors.Count, p.Providers.Count)).ToList();
        }
    }

    public IReadOnlyList<EditorExtensionDiagnostic> Diagnostics
    {
        get { lock (_gate) return _diagnostics.ToList(); }
    }

    public IReadOnlyList<EditorCommandInfo> Commands
    {
        get
        {
            lock (_gate)
                return _plugins.SelectMany(p => p.Commands.Select(c => new EditorCommandInfo(p.Id, p.Name, c.Key, c.Descriptor))).ToList();
        }
    }

    public IReadOnlyList<EditorPanelInfo> Panels
    {
        get
        {
            lock (_gate)
                return _plugins.SelectMany(p => p.Panels.Select(c => new EditorPanelInfo(p.Id, p.Name, c.Key, c.Descriptor))).ToList();
        }
    }

    public IReadOnlyList<EditorResourceProviderInfo> ResourceProviders
    {
        get
        {
            lock (_gate)
                return _plugins.SelectMany(p => p.Providers.Select(c => new EditorResourceProviderInfo(p.Id, p.Name, c.Key, c.Descriptor))).ToList();
        }
    }

    public int PluginCount { get { lock (_gate) return _plugins.Count; } }
    public int DiagnosticCount { get { lock (_gate) return _diagnostics.Count; } }

    /// <summary>Registers one plugin transactionally. A bad id, a throwing RegisterEditor or a duplicate plugin id
    /// leaves the registry exactly as it was.</summary>
    public bool Register(IEditorPlugin plugin, Action<string>? log, out string error)
    {
        error = "";
        if (plugin == null) { error = "plugin is null"; return false; }
        string id = (plugin.EditorId ?? "").Trim();
        string name = (plugin.EditorName ?? "").Trim();
        if (!IdPattern.IsMatch(id))
        {
            error = "editor plugin id must be 2-64 chars of a-z, 0-9, dot, underscore or dash";
            return false;
        }
        if (name.Length == 0)
        {
            error = "editor plugin '" + id + "' has an empty name";
            return false;
        }

        lock (_gate)
        {
            if (_plugins.Any(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase)))
            {
                error = "an editor plugin with id '" + id + "' is already registered";
                return false;
            }
            if (_diagnostics.Count >= MaxDiagnostics) _diagnostics.RemoveRange(0, _diagnostics.Count - MaxDiagnostics + 1);
        }

        var stage = new StagingHost(id, log);
        try
        {
            plugin.RegisterEditor(stage);
        }
        catch (Exception ex)
        {
            string message = "editor plugin '" + id + "' RegisterEditor threw: " + ex.Message;
            AddDiagnostic(id, "register", message);
            log?.Invoke(message);
            error = message;
            return false;
        }

        lock (_gate)
        {
            foreach (var c in stage.Commands)
            {
                if (_plugins.SelectMany(p => p.Commands).Any(x => string.Equals(x.Key, c.Key, StringComparison.Ordinal)))
                {
                    StageProblem(id, "command duplicate '" + c.Key + "' was skipped", log);
                    continue;
                }
                stage.AcceptedCommands.Add(c);
            }
            foreach (var c in stage.Panels)
            {
                if (_plugins.SelectMany(p => p.Panels).Any(x => string.Equals(x.Key, c.Key, StringComparison.Ordinal)))
                {
                    StageProblem(id, "panel duplicate '" + c.Key + "' was skipped", log);
                    continue;
                }
                stage.AcceptedPanels.Add(c);
            }
            foreach (var c in stage.Inspectors)
            {
                if (_plugins.SelectMany(p => p.Inspectors).Any(x => string.Equals(x.Key, c.Key, StringComparison.Ordinal)))
                {
                    StageProblem(id, "inspector duplicate '" + c.Key + "' was skipped", log);
                    continue;
                }
                stage.AcceptedInspectors.Add(c);
            }
            foreach (var c in stage.Providers)
            {
                if (_plugins.SelectMany(p => p.Providers).Any(x => string.Equals(x.Key, c.Key, StringComparison.Ordinal)))
                {
                    StageProblem(id, "resource provider duplicate '" + c.Key + "' was skipped", log);
                    continue;
                }
                stage.AcceptedProviders.Add(c);
            }

            _plugins.Add(new ActivePlugin
            {
                Plugin = plugin,
                Id = id,
                Name = name,
                Commands = stage.AcceptedCommands.ToList(),
                Panels = stage.AcceptedPanels.ToList(),
                Inspectors = stage.AcceptedInspectors.ToList(),
                Providers = stage.AcceptedProviders.ToList(),
            });
        }

        string ok = "editor plugin '" + id + "' registered " + stage.AcceptedCommands.Count + " command(s), "
            + stage.AcceptedPanels.Count + " panel(s), " + stage.AcceptedInspectors.Count + " inspector(s), "
            + stage.AcceptedProviders.Count + " resource provider(s)";
        log?.Invoke(ok);
        error = "";
        return true;
    }

    /// <summary>Unregisters every plugin in reverse registration order. Contributions are removed even if the
    /// plugin's own UnregisterEditor throws; that failure is only a diagnostic.</summary>
    public int UnregisterAll(Action<string>? log = null)
    {
        List<ActivePlugin> snapshot;
        lock (_gate)
        {
            snapshot = _plugins.ToList();
            _plugins.Clear();
        }
        for (int i = snapshot.Count - 1; i >= 0; i--)
        {
            var active = snapshot[i];
            try { active.Plugin.UnregisterEditor(new StagingHost(active.Id, log)); }
            catch (Exception ex)
            {
                string message = "editor plugin '" + active.Id + "' UnregisterEditor threw: " + ex.Message;
                AddDiagnostic(active.Id, "unregister", message);
                log?.Invoke(message);
            }
        }
        return snapshot.Count;
    }

    /// <summary>Runs a command; a throwing command becomes a visible message plus a diagnostic, never an exception
    /// on the UI thread.</summary>
    public string RunCommand(string key, EditorWorkspaceContext context)
    {
        string pluginId = "";
        EditorCommandDescriptor? descriptor = null;
        lock (_gate)
        {
            foreach (var plugin in _plugins)
            {
                var hit = plugin.Commands.FirstOrDefault(c => string.Equals(c.Key, key, StringComparison.Ordinal));
                if (hit.Descriptor == null) continue;
                pluginId = plugin.Id;
                descriptor = hit.Descriptor;
                break;
            }
        }
        if (descriptor == null) return "unknown editor command: " + key;
        try
        {
            return (descriptor.Run(context) ?? "").Trim();
        }
        catch (Exception ex)
        {
            string message = "editor command '" + key + "' failed: " + ex.Message;
            AddDiagnostic(pluginId, "command", message);
            return message;
        }
    }

    /// <summary>Builds one panel. A failure is returned as readable text so the user still sees what happened.</summary>
    public string BuildPanel(string key, EditorWorkspaceContext context)
    {
        (string PluginId, EditorPanelDescriptor Descriptor)? found = null;
        lock (_gate)
        {
            foreach (var p in _plugins)
            {
                var hit = p.Panels.FirstOrDefault(x => string.Equals(x.Key, key, StringComparison.Ordinal));
                if (hit.Descriptor != null) { found = (p.Id, hit.Descriptor); break; }
            }
        }
        if (found == null) return "Unknown editor panel: " + key;
        try
        {
            string text = found.Value.Descriptor.Build(context) ?? "";
            if (text.Length > MaxPanelChars) text = text[..MaxPanelChars] + Environment.NewLine + "(panel truncated by the host)";
            return text;
        }
        catch (Exception ex)
        {
            string message = "editor panel '" + key + "' failed: " + ex.Message;
            AddDiagnostic(found.Value.PluginId, "panel", message);
            return message;
        }
    }

    /// <summary>Collects inspector rows from every plugin, one failing plugin at a time. The host rows are not
    /// touched, so a broken extension cannot blank the inspector.</summary>
    public IReadOnlyList<EditorProperty> InspectorRows(EditorWorkspaceContext context)
    {
        var rows = new List<EditorProperty>();
        List<(string PluginId, EditorInspectorDescriptor Descriptor)> snapshot;
        lock (_gate)
            snapshot = _plugins.SelectMany(p => p.Inspectors.Select(x => (p.Id, x.Descriptor))).ToList();
        foreach (var (pluginId, descriptor) in snapshot)
        {
            if (rows.Count >= MaxInspectorRows) break;
            try
            {
                var produced = descriptor.Build(context);
                if (produced == null) continue;
                foreach (var row in produced.Take(MaxInspectorRowsPerPlugin))
                {
                    if (row == null) continue;
                    string value = row.Value ?? "";
                    if (value.Length > MaxInspectorValue) value = value[..MaxInspectorValue] + "…";
                    rows.Add(new EditorProperty(row.Name ?? "", value));
                    if (rows.Count >= MaxInspectorRows) break;
                }
            }
            catch (Exception ex)
            {
                AddDiagnostic(pluginId, "inspector", "editor inspector '" + descriptor.Id + "' failed: " + ex.Message);
            }
        }
        return rows;
    }

    public IReadOnlyList<EditorResourceItem> ListResources(string providerKey, EditorWorkspaceContext context)
    {
        (string PluginId, EditorResourceProviderDescriptor Descriptor)? found = null;
        lock (_gate)
        {
            foreach (var p in _plugins)
            {
                var hit = p.Providers.FirstOrDefault(x => string.Equals(x.Key, providerKey, StringComparison.Ordinal));
                if (hit.Descriptor != null) { found = (p.Id, hit.Descriptor); break; }
            }
        }
        if (found == null) return Array.Empty<EditorResourceItem>();
        try
        {
            var items = found.Value.Descriptor.List(context);
            if (items == null) return Array.Empty<EditorResourceItem>();
            return items.Where(i => i != null && !string.IsNullOrEmpty(i.Key))
                .Take(MaxResourceItems)
                .Select(i => new EditorResourceItem(
                    i.Key,
                    Clip(i.Title, MaxText),
                    Clip(i.Summary, MaxText)))
                .ToList();
        }
        catch (Exception ex)
        {
            AddDiagnostic(found.Value.PluginId, "resources", "editor resource provider '" + providerKey + "' failed: " + ex.Message);
            return Array.Empty<EditorResourceItem>();
        }
    }

    public string DescribeResource(string providerKey, EditorResourceItem item, EditorWorkspaceContext context)
    {
        (string PluginId, EditorResourceProviderDescriptor Descriptor)? found = null;
        lock (_gate)
        {
            foreach (var p in _plugins)
            {
                var hit = p.Providers.FirstOrDefault(x => string.Equals(x.Key, providerKey, StringComparison.Ordinal));
                if (hit.Descriptor != null) { found = (p.Id, hit.Descriptor); break; }
            }
        }
        if (found == null) return "Unknown editor resource provider: " + providerKey;
        try
        {
            return found.Value.Descriptor.Describe(context, item) ?? "";
        }
        catch (Exception ex)
        {
            string message = "editor resource '" + providerKey + "/" + item.Key + "' failed: " + ex.Message;
            AddDiagnostic(found.Value.PluginId, "resources", message);
            return message;
        }
    }

    public string ProviderTitle(string providerKey)
    {
        lock (_gate)
            return _plugins.SelectMany(p => p.Providers)
                .FirstOrDefault(x => string.Equals(x.Key, providerKey, StringComparison.Ordinal)).Descriptor?.Title ?? providerKey;
    }

    private static string Clip(string? text, int max)
    {
        string value = text ?? "";
        return value.Length <= max ? value : value[..max] + "…";
    }

    private void StageProblem(string pluginId, string message, Action<string>? log)
    {
        AddDiagnostic(pluginId, "register", message);
        log?.Invoke("editor plugin '" + pluginId + "': " + message);
    }

    private void AddDiagnostic(string pluginId, string stage, string message)
    {
        lock (_gate)
        {
            if (_diagnostics.Count >= MaxDiagnostics) _diagnostics.RemoveRange(0, _diagnostics.Count - MaxDiagnostics + 1);
            _diagnostics.Add(new EditorExtensionDiagnostic(pluginId, stage, message));
        }
    }

    /// <summary>Staging host: validates descriptors before they reach the registry, and prefixes every id with the
    /// plugin id so two plugins can use the same local id without colliding.</summary>
    private sealed class StagingHost : IEditorExtensionHost
    {
        private readonly string _pluginId;
        private readonly Action<string>? _log;
        public readonly List<(string Key, EditorCommandDescriptor Descriptor)> Commands = new();
        public readonly List<(string Key, EditorPanelDescriptor Descriptor)> Panels = new();
        public readonly List<(string Key, EditorInspectorDescriptor Descriptor)> Inspectors = new();
        public readonly List<(string Key, EditorResourceProviderDescriptor Descriptor)> Providers = new();
        public List<(string Key, EditorCommandDescriptor Descriptor)> AcceptedCommands = new();
        public List<(string Key, EditorPanelDescriptor Descriptor)> AcceptedPanels = new();
        public List<(string Key, EditorInspectorDescriptor Descriptor)> AcceptedInspectors = new();
        public List<(string Key, EditorResourceProviderDescriptor Descriptor)> AcceptedProviders = new();

        public StagingHost(string pluginId, Action<string>? log)
        {
            _pluginId = pluginId;
            _log = log;
        }

        public void AddCommand(EditorCommandDescriptor command)
        {
            if (!Validate(command?.Id, command?.Title, command?.Run != null, "command")) return;
            string key = _pluginId + "/" + command!.Id.Trim();
            if (Commands.Any(c => c.Key == key)) { Skip(key); return; }
            Commands.Add((key, command));
        }

        public void AddPanel(EditorPanelDescriptor panel)
        {
            if (!Validate(panel?.Id, panel?.Title, panel?.Build != null, "panel")) return;
            string key = _pluginId + "/" + panel!.Id.Trim();
            if (Panels.Any(c => c.Key == key)) { Skip(key); return; }
            Panels.Add((key, panel));
        }

        public void AddInspector(EditorInspectorDescriptor inspector)
        {
            if (!Validate(inspector?.Id, inspector?.Title, inspector?.Build != null, "inspector")) return;
            string key = _pluginId + "/" + inspector!.Id.Trim();
            if (Inspectors.Any(c => c.Key == key)) { Skip(key); return; }
            Inspectors.Add((key, inspector));
        }

        public void AddResourceProvider(EditorResourceProviderDescriptor provider)
        {
            if (!Validate(provider?.Id, provider?.Title, provider?.List != null && provider?.Describe != null, "resource provider")) return;
            string key = _pluginId + "/" + provider!.Id.Trim();
            if (Providers.Any(c => c.Key == key)) { Skip(key); return; }
            Providers.Add((key, provider));
        }

        private bool Validate(string? id, string? title, bool hasCallback, string kind)
        {
            if (string.IsNullOrWhiteSpace(id) || !IdPattern.IsMatch(id.Trim()))
            {
                Problem(kind + " id must be 2-64 chars of a-z, 0-9, dot, underscore or dash");
                return false;
            }
            if (string.IsNullOrWhiteSpace(title))
            {
                Problem(kind + " '" + id + "' has an empty title");
                return false;
            }
            if (!hasCallback)
            {
                Problem(kind + " '" + id + "' has no callback");
                return false;
            }
            return true;
        }

        private void Skip(string key)
        {
            Problem("duplicate contribution '" + key + "' was skipped");
        }

        private void Problem(string message)
        {
            _log?.Invoke("editor plugin '" + _pluginId + "': " + message);
        }
    }
}