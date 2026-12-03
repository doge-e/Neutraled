namespace NtlMapEdit;

/// <summary>
/// Task 25: the window used to have a single dirty flag (the map document), so the sidecar config could be out of
/// sync with disk without any of the three places that report "unsaved" knowing about it:
/// in particular a failed sidecar write during Save() left the title bar clean even though battles / dialogue /
/// cutscenes / settings / text overrides had not been written, and closing the window then silently dropped them.
///
/// This type keeps the two states apart and owns the exact strings the title bar, the status bar and the closing
/// prompt use, so every combination is unit-testable without a window.
/// </summary>
internal sealed class UnsavedWork
{
    /// <summary>True when a sidecar write failed and its content has not reached disk yet.</summary>
    public bool ConfigDirty { get; private set; }

    public void MarkConfigSaved() => ConfigDirty = false;

    public void MarkConfigFailed() => ConfigDirty = true;

    /// <summary>Opening a different data.win replaces both states (the sidecar is reloaded from disk).</summary>
    public void Reset() => ConfigDirty = false;

    public static bool Any(bool mapDirty, bool configDirty) => mapDirty || configDirty;

    /// <summary>Title-bar suffix. The editor never showed two markers, so both states collapse into the same asterisk.</summary>
    public static string TitleMarker(bool mapDirty, bool configDirty) => Any(mapDirty, configDirty) ? " *" : "";

    /// <summary>Status-bar suffix on the room panel ("room_krisroom · 320x240 · ... * unsaved").</summary>
    public static string StatusMarker(bool mapDirty, bool configDirty) => Any(mapDirty, configDirty) ? "  * unsaved" : "";

    // The map-only strings are the ones the editor already shipped; MerStrings has translations for them,
    // and MerDialog runs the whole string through MerLang.T, so the constants must stay byte-identical.
    public const string MapPrompt = "The current file has unsaved changes.\n\nSave before exiting?";
    public const string ConfigPrompt = "The editor config (battles / dialogue / cutscenes / settings / text overrides) has not been written to disk.\n\nWrite it before exiting?";
    public const string BothPrompt = "Both the current file and the editor config have unsaved changes.\n\nSave them before exiting?";

    public const string OpenMapPrompt = "The current file has unsaved changes. Open a new file anyway?";
    public const string OpenConfigPrompt = "The editor config has not been written to disk. Open a new file anyway?";
    public const string OpenBothPrompt = "The current file and the editor config have unsaved changes. Open a new file anyway?";

    public static string ClosingPrompt(bool mapDirty, bool configDirty)
        => mapDirty && configDirty ? BothPrompt : configDirty ? ConfigPrompt : MapPrompt;

    public static string OpenPrompt(bool mapDirty, bool configDirty)
        => mapDirty && configDirty ? OpenBothPrompt : configDirty ? OpenConfigPrompt : OpenMapPrompt;

    /// <summary>Short phrase for status lines and save-failure messages ("map file + editor config").</summary>
    public static string Describe(bool mapDirty, bool configDirty)
        => mapDirty && configDirty ? "map file + editor config" : configDirty ? "editor config" : mapDirty ? "map file" : "nothing";
}
