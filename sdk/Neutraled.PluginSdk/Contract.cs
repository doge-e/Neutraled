// Neutraled plugin contract — **the single source of truth**.
//
// The same file is compiled on both sides:
//   * sdk\Neutraled.PluginSdk\Neutraled.PluginSdk.csproj produces ntl-builder.dll, for third-party plugins to reference
//   * builder\Neutraled.Builder.csproj (link-compiled via <Compile Include ... Link>) produces the library ntl-builder.dll (referenced by the ntl-gui.exe host)
// Both sides use AssemblyName ntl-builder and namespace Neutraled.Builder — so a TypeRef to
// "ntl-builder!Neutraled.Builder.INeutraledPlugin" inside a plugin DLL is short-circuited at runtime by PluginHost's Resolving
// hook back to the host's copy; there is only ever one type, so the cast holds (see the PluginHost class header comment, "lesson 1").
//
// ★ Constraint: this file must compile on its own, without builder — BCL only, no using Paths / Lang / SharpCompress,
//   and no reference to UndertaleModLib. When adding contract members, update the hook / permission tables in sdk\README.md too.
using System.Text.Json.Serialization;

namespace Neutraled.Builder;

/// <summary>Plugin permission vocabulary (the permissions section of plugin.json).
/// **Cooperative permissions**: the host really checks only the capabilities it exposes (ReadConfig / WriteConfig and the like);
/// plugins are in-process C# code — once loaded they hold every permission of the host, and no in-process sandbox can stop that.
/// So what is guaranteed here is "**undeclared means always refused**" (a real host-side check, not decoration),
/// not "declared means always safe". Values per SPEC §3.5: files.read/write, mods.read/write, proc.run, net.http, game.data.</summary>
public static class PluginPermissions
{
    public const string FilesRead = "files.read";
    public const string FilesWrite = "files.write";
    public const string ModsRead = "mods.read";
    public const string ModsWrite = "mods.write";
    public const string ProcRun = "proc.run";
    public const string NetHttp = "net.http";
    public const string GameData = "game.data";

    /// <summary>All known permissions. Unlisted permissions only produce a diagnostic warning and never block — plugins may define their own namespaces.</summary>
    public static readonly IReadOnlyList<string> All = new[]
    {
        FilesRead, FilesWrite, ModsRead, ModsWrite, ProcRun, NetHttp, GameData
    };
}

/// <summary>Plugin registration state (values of PluginEntry.State; plain ASCII data words, so --plugin-list can be asserted with grep).
///   enabled    manifest valid + enabled (the default)
///   disabled   manifest valid + plugin.json has enabled=false
///   installed  manifest valid but the entry assembly does not exist (not built yet / not downloaded yet)
///   broken     manifest parse failed, illegal id, or id does not match the directory name (enable/disable refused)
///   local-only a DLL is present in the directory but there is no plugin.json (dropped in by hand); registered but never loaded</summary>
public static class PluginStates
{
    public const string Enabled = "enabled";
    public const string Disabled = "disabled";
    public const string Installed = "installed";
    public const string Broken = "broken";
    public const string LocalOnly = "local-only";
}

/// <summary>Plugin manifest (plugins/&lt;dir&gt;/plugin.json).
/// On-disk keys are consistently lowercase-with-underscores (same style as mod.json); reading uses Paths.Json (case-insensitive + comments/trailing commas allowed)
/// → hand-written "Id" / "MinBuilder" are accepted, while write-back keeps this model's key names.
/// **enabled is not here**: Plugins reads-modifies-writes it through JsonNode so the plugin's own unknown keys are never overwritten.</summary>
public sealed class PluginManifest
{
    /// <summary>Unique id (must equal the plugin directory name, otherwise enable/disable is refused).</summary>
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("version")] public string Version { get; set; } = "0.0.0";
    [JsonPropertyName("author")] public string Author { get; set; } = "";
    [JsonPropertyName("description")] public string Description { get; set; } = "";

    /// <summary>Relative assembly path, e.g. plugin.dll. Must be a relative path inside the plugin directory (escaping it means broken).</summary>
    [JsonPropertyName("entry")] public string Entry { get; set; } = "";

    /// <summary>Full name of the entry type (e.g. MyPlugin.MyPluginClass); empty → automatically take the first non-abstract type in the assembly implementing INeutraledPlugin.</summary>
    [JsonPropertyName("type")] public string Type { get; set; } = "";

    /// <summary>Declared permissions (see PluginPermissions). **Undeclared = the host always refuses**.</summary>
    [JsonPropertyName("permissions")] public List<string> Permissions { get; set; } = new();

    /// <summary>Plugin ids this one depends on (load order is topologically sorted by them; a missing dependency → skip this plugin and explain why).</summary>
    [JsonPropertyName("requires")] public List<string> Requires { get; set; } = new();

    /// <summary>Mutually exclusive plugin ids (if the other is already loaded → this one does not load, so two sets of hooks cannot fight).</summary>
    [JsonPropertyName("conflicts")] public List<string> Conflicts { get; set; } = new();

    /// <summary>Minimum builder version (compared with Paths.ApiVersion); not satisfied → broken.</summary>
    [JsonPropertyName("min_builder")] public string MinBuilder { get; set; } = "";
}

/// <summary>Plugin entry interface. A plugin DLL must reference this type from ntl-builder.dll (the SDK artifact, whose AssemblyName matches the host)
/// — at runtime the host forces the host assembly to resolve back to the host's copy; see PluginHost's Resolving hook.</summary>
public interface INeutraledPlugin
{
    string Id { get; }
    void OnInit(IPluginContext ctx);
    void OnShutdown(IPluginContext ctx);

    /// <summary>Hook names are in PluginHooks; returning non-zero = veto/abort the operation (and write the reason for the user with SetResult).</summary>
    int OnHook(string hook, IPluginContext ctx);
}

/// <summary>Context the host hands to plugins. Every sensitive surface (config read/write) performs one more permission check **at the call site**.</summary>
public interface IPluginContext
{
    string GameRoot { get; }
    string NeutraledRoot { get; }
    string PluginDir { get; }
    IReadOnlyList<string> Permissions { get; }
    string Language { get; }

    /// <summary>Hook payload (JSON text); null during OnInit/OnShutdown.</summary>
    string? Data { get; }

    void SetResult(string json);

    /// <summary>Printed with the prefix [plugin &lt;id&gt;].</summary>
    void Log(string message);
    void Warn(string message);

    bool HasPermission(string perm);
    string? ReadConfig(string key);
    void WriteConfig(string key, string? value);
}

/// <summary>Hook name constants (one-to-one with the strings in PluginHost.Fire).
/// Names use underscores because they are also **stable identifiers written to logs and plugin docs**; they do not participate in i18n.</summary>
public static class PluginHooks
{
    public const string BeforeDeploy = "before_deploy";
    public const string AfterDeploy = "after_deploy";
    public const string BeforeImport = "before_import";
    public const string AfterImport = "after_import";
    public const string OnCommand = "on_command";
    public const string BeforeExit = "before_exit";

    /// <summary>All known hooks (order = documentation order).</summary>
    public static readonly IReadOnlyList<string> All = new[]
    {
        BeforeDeploy, AfterDeploy, BeforeImport, AfterImport, OnCommand, BeforeExit
    };

    /// <summary>Unknown hooks return false — Fire **does not report an error** for them; it quietly returns 0.</summary>
    public static bool IsKnown(string? hook) =>
        !string.IsNullOrWhiteSpace(hook) && All.Contains(hook, StringComparer.Ordinal);
}

/// <summary>Optional interface: a plugin **declares** which hooks it implements.
/// After a successful load the host registers them in HookLog (printed by --plugin-hooks),
/// which makes "the plugin loaded successfully" and "the hook list is empty" two distinguishable facts —
/// HookLog used to be written only by Fire, and it is empty when no operation has triggered it.
/// Deriving from PluginBase implements this interface automatically.</summary>
public interface IHookDeclaringPlugin
{
    /// <summary>Declared hook names (prefer the PluginHooks constants; undeclared hooks are still delivered to OnHook).</summary>
    IReadOnlyList<string> DeclaredHooks { get; }
}

/// <summary>Plugin base class (the recommended style): default implementations for all three members, so a plugin only overrides what it cares about.
/// Implement INeutraledPlugin directly when you need full control over loading details.</summary>
public abstract class PluginBase : INeutraledPlugin, IHookDeclaringPlugin
{
    /// <summary>Plugin id; must match plugin.json's id and the plugin directory name.</summary>
    public abstract string Id { get; }

    /// <summary>Initialization (called immediately after a successful load). Throwing marks this plugin as failed to load; other plugins are unaffected.</summary>
    public virtual void OnInit(IPluginContext ctx) { }

    /// <summary>Shutdown (called before unload).</summary>
    public virtual void OnShutdown(IPluginContext ctx) { }

    /// <summary>Hook handling: the base class always returns 0 (no veto). Override and handle only the hooks you care about.</summary>
    public virtual int OnHook(string hook, IPluginContext ctx) => 0;

    /// <summary>The hooks this plugin actually handles (display and documentation only; defaults to "all").
    /// Narrow it to the ones your switch really handles and the --plugin-hooks output matches the code.</summary>
    protected virtual IReadOnlyList<string> Hooks => PluginHooks.All;

    IReadOnlyList<string> IHookDeclaringPlugin.DeclaredHooks => Hooks;
}

// ---------------------------------------------------------------------------------------------------
// Editor extension contract (task 73)
//
// The build-time plugin contract above stays unchanged. These types are the *editor* half: a plugin that
// implements INeutraledPlugin may ALSO implement IEditorPlugin, and the Creator Studio then lets it add
// commands, text panels, inspector rows and read-only resource providers.
//
// Deliberate limits (read before extending this file):
//   * BCL only. This file is compiled into both the SDK helper and ntl-builder, and must never reference
//     WinForms, UndertaleModLib or the map editor. That is why a panel is plain text and a resource is a
//     small record instead of a Control / UndertaleObject. The host owns every pixel and every model write.
//   * No model access. Editor callbacks receive strings and metadata only. They cannot reach GameData, the
//     open UndertaleData, the map editor controls or the file system through this API.
//   * Permissions are declarative, not a sandbox. The same warning as PluginPermissions applies: plugins
//     run in-process, so a malicious DLL can still do whatever the user can. These values are shown to the
//     user and let the host refuse privileged *services* it offers; they do not isolate arbitrary code.
//   * Exceptions are contained by the host: a callback that throws is recorded as a diagnostic and its
//     contribution is skipped. Registration itself is transactional: if RegisterEditor throws, nothing it
//     added is kept.
// ---------------------------------------------------------------------------------------------------

/// <summary>One read-only property shown in the Creator Studio inspector. A plugin can only add rows; the
/// host's own document/resource rows stay first and cannot be replaced.</summary>
public sealed record EditorProperty(string Name, string Value);

/// <summary>A read-only resource contributed by a plugin. It is not an UndertaleData object: it is a small
/// record the plugin can enumerate, describe and let the user open as a text tab. The host never writes it.</summary>
public sealed record EditorResourceItem(string Key, string Title, string Summary);

/// <summary>Snapshot passed to every editor callback. It is immutable data, never a live model handle.</summary>
public sealed record EditorWorkspaceContext(
    string DataPath,
    string? ProjectRoot,
    int Chapter,
    string Language,
    string ActiveDocumentId,
    string ActiveDocumentTitle,
    string ActiveDocumentKind,
    bool ActiveDocumentDirty,
    string? SelectedResourceCategory,
    string? SelectedResourceName,
    IReadOnlyList<string> ResourceNames);

/// <summary>Runs a command and returns a short human-readable result (null/empty = done quietly).</summary>
public delegate string? EditorCommandHandler(EditorWorkspaceContext context);

/// <summary>Builds a read-only text panel. Newlines are preserved; the host truncates pathological output.</summary>
public delegate string? EditorPanelBuilder(EditorWorkspaceContext context);

/// <summary>Adds inspector rows. Return null/empty when the extension does not apply to this document.</summary>
public delegate IReadOnlyList<EditorProperty>? EditorInspectorBuilder(EditorWorkspaceContext context);

/// <summary>Lists plugin resources. The host caps the number and the text length.</summary>
public delegate IReadOnlyList<EditorResourceItem>? EditorResourceLister(EditorWorkspaceContext context);

/// <summary>Describes one plugin resource as read-only text for a tab.</summary>
public delegate string? EditorResourceDescriber(EditorWorkspaceContext context, EditorResourceItem item);

/// <summary>A command contributed to the workspace command menu.</summary>
public sealed record EditorCommandDescriptor(
    string Id,
    string Title,
    string Description,
    EditorCommandHandler Run);

/// <summary>A read-only text panel contributed to the workspace.</summary>
public sealed record EditorPanelDescriptor(
    string Id,
    string Title,
    string Description,
    EditorPanelBuilder Build);

/// <summary>Extra inspector rows for a document / selected resource.</summary>
public sealed record EditorInspectorDescriptor(
    string Id,
    string Title,
    EditorInspectorBuilder Build);

/// <summary>A read-only resource family shown under the workspace's Extensions node.</summary>
public sealed record EditorResourceProviderDescriptor(
    string Id,
    string Title,
    string Description,
    EditorResourceLister List,
    EditorResourceDescriber Describe);

/// <summary>Registration surface handed to a plugin. The host validates ids, ignores invalid descriptors with
/// a diagnostic, and stages everything until RegisterEditor returns successfully.</summary>
public interface IEditorExtensionHost
{
    void AddCommand(EditorCommandDescriptor command);
    void AddPanel(EditorPanelDescriptor panel);
    void AddInspector(EditorInspectorDescriptor inspector);
    void AddResourceProvider(EditorResourceProviderDescriptor provider);
}

/// <summary>Optional interface implemented alongside INeutraledPlugin. A plugin may register editor
/// extensions without adding any build-time hook, and vice versa.</summary>
public interface IEditorPlugin
{
    /// <summary>Stable id (same style as the module ids: 2-64 chars, a-z, 0-9, dot, underscore, dash).</summary>
    string EditorId { get; }

    /// <summary>Display name shown in the Extensions menu.</summary>
    string EditorName { get; }

    /// <summary>Display version (may be empty).</summary>
    string EditorVersion { get; }

    /// <summary>Declarative permissions for display; see the warning above (not a sandbox).</summary>
    IReadOnlyList<string> EditorPermissions { get; }

    /// <summary>Adds editor contributions. Throwing rolls back everything staged during this call.</summary>
    void RegisterEditor(IEditorExtensionHost host);

    /// <summary>Removes editor contributions before the plugin is unloaded. Throwing is contained by the host.</summary>
    void UnregisterEditor(IEditorExtensionHost host);
}
