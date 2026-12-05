using System.Windows.Forms;
using Neutraled.Builder;

namespace NtlMapEdit;

/// <summary>Result of one explicit editor-plugin reload (the Studio never loads plugins implicitly on open).</summary>
public sealed record EditorPluginLoadResult(
    int PluginCount,
    int EditorPluginCount,
    int Failed,
    IReadOnlyList<string> Messages);

/// <summary>
/// Task 73 bridge between the existing build-time PluginHost and the editor extension registry. The build hooks
/// stay untouched and are still owned by PluginHost; this class only looks at active plugin instances that also
/// implement IEditorPlugin and registers their editor contributions.
///
/// Load is explicit (the Extensions menu), never part of opening a Studio tab, so a plugin's OnInit cannot run
/// just because somebody opened the workspace.
/// </summary>
public static class EditorPluginBridge
{
    public static EditorPluginLoadResult Reload(string? gameRoot, EditorExtensionRegistry registry, Action<string> log)
    {
        ArgumentNullException.ThrowIfNull(registry);
        var messages = new List<string>();
        void Note(string message)
        {
            if (string.IsNullOrWhiteSpace(message)) return;
            messages.Add(message);
            try { log(message); } catch { }
        }

        registry.UnregisterAll(Note);
        if (string.IsNullOrWhiteSpace(gameRoot))
        {
            Note("editor plugins were not reloaded: the game root is not resolved");
            return new EditorPluginLoadResult(0, 0, 0, messages);
        }

        int failed;
        try
        {
            failed = PluginHost.Load(gameRoot);
        }
        catch (Exception ex)
        {
            Note("plugin host load failed: " + ex.Message);
            return new EditorPluginLoadResult(0, 0, 1, messages);
        }

        var active = PluginHost.ActivePlugins;
        int editor = 0;
        foreach (var plugin in active)
        {
            if (plugin is not IEditorPlugin editorPlugin) continue;
            if (registry.Register(editorPlugin, Note, out string error))
            {
                editor++;
                Note("editor plugin loaded: " + editorPlugin.EditorId + " (" + editorPlugin.EditorName + ")");
            }
            else
            {
                Note("editor plugin rejected (" + editorPlugin.EditorId + "): " + error);
                failed++;
            }
        }

        if (active.Count == 0) Note("no enabled plugins were found under " + gameRoot);
        else if (editor == 0) Note(active.Count + " plugin(s) loaded, but none implements the editor extension contract");
        else Note(editor + " editor plugin(s) registered; build-time hooks remain owned by the plugin host");
        return new EditorPluginLoadResult(active.Count, editor, failed, messages);
    }
}
