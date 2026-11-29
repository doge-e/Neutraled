namespace Neutraled.Gui;

/// <summary>
/// Fast deploy (optional switch): when enabled, appends --fast-deploy to builder,
/// skipping the "input function redirection" step (about 20 seconds on chapter5; about 1 second on a cache hit).
/// Cost: "console input blocking" stops working inside the chapter -- the console still opens, but the game's own
/// keyboard_check_direct still sees the key presses.
///
/// Persisted to: Neutraled/gui_deploy.txt (same directory and same conventions as gui_lang.txt);
/// builder's config.json is left untouched.
/// </summary>
public static class DeployOptions
{
    /// <summary>true = append --fast-deploy when deploying; defaults to false (keep the full deploy).</summary>
    public static bool FastDeploy { get; set; }

    /// <summary>Path of the settings file (its content is just 0/1).</summary>
    public static string SettingsPath(string neutraledRoot) =>
        Path.Combine(neutraledRoot, "gui_deploy.txt");

    public static void Load(string neutraledRoot)
    {
        try
        {
            var f = SettingsPath(neutraledRoot);
            if (File.Exists(f)) FastDeploy = ParseFlag(File.ReadAllText(f));
        }
        catch { /* keep the default (off) if it cannot be read */ }
    }

    public static void Save(string neutraledRoot)
    {
        try { File.WriteAllText(SettingsPath(neutraledRoot), FastDeploy ? "1" : "0"); } catch { }
    }

    /// <summary>Lenient parsing: accepts 1/0, true/false, on/off, yes/no; anything else counts as off.
    /// Note: this is for "settings file content"; for command-line arguments use <see cref="TryParseFlag"/>,
    /// where an invalid value must exit with an error instead of silently counting as off (GUI-L12).</summary>
    public static bool ParseFlag(string? text)
    {
        var v = (text ?? "").Trim().ToLowerInvariant();
        return v is "1" or "true" or "on" or "yes" or "fast";
    }

    /// <summary>Strict command-line parsing: only on/off (also accepts true/false, 1/0, yes/no as aliases);
    /// any other string returns false (the caller should print usage and exit with code 2, and **must not write the settings file**).</summary>
    public static bool TryParseFlag(string? text, out bool value)
    {
        switch ((text ?? "").Trim().ToLowerInvariant())
        {
            case "on": case "true": case "1": case "yes": value = true; return true;
            case "off": case "false": case "0": case "no": value = false; return true;
            default: value = false; return false;
        }
    }

    /// <summary>Appends --fast-deploy to the command line; returns it unchanged when off (no extra spaces).</summary>
    public static string AppendFastDeploy(string args) =>
        FastDeploy ? args + " --fast-deploy" : args;
}
