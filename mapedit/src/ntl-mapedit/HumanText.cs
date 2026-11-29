using System.Globalization;
using System.Windows.Forms;

namespace NtlMapEdit;

/// <summary>
/// Translates GameMaker engine terms into wording a complete beginner can understand.
///
/// **Presentation** only: takes no part in condition evaluation, does not change decompiled output, and never writes back to data.win.
/// Event names look like `Other_10` / `Create_0` / `Draw_0` / `KeyPress_90` / `Collision_obj_x`.
///
/// Convention (DELTARUNE's usage, not a GM rule): `Other_10` means "the player presses the interact key (Z)",
/// so it is translated separately as "when the player presses the interact key"; all other Other_* keep their GM numbered meaning.
/// </summary>
public static class HumanText
{
    private static readonly Dictionary<int, string> OtherEvents = new()
    {
        [0] = "Outside room",
        [1] = "Intersect boundary",
        [2] = "Game start",
        [3] = "Game end",
        [4] = "Room start",
        [5] = "Room end",
        [6] = "No more lives",
        [7] = "No more health",
        [8] = "Animation end",
        [9] = "End of path",
        [10] = "Player presses the interact key (Z)",       // DELTARUNE convention: Other_10 = interact (Z)
        [11] = "Player picks up / uses an item",
        [12] = "User event 2 (object-defined)",
        [13] = "User event 3 (object-defined)",
        [14] = "User event 4 (object-defined)",
        [15] = "User event 5 (object-defined)",
    };

    /// <summary>Engine event name → plain words. Returns the input unchanged when unrecognized (never returns empty).</summary>
    public static string Event(string? engineName)
    {
        if (string.IsNullOrWhiteSpace(engineName)) return "";
        string name = engineName.Trim();
        int us = name.IndexOf('_');
        string head = us < 0 ? name : name[..us];
        string tail = us < 0 ? "" : name[(us + 1)..];
        switch (head)
        {
            case "Create": return "Instance created";
            case "PreCreate": return "Before instance creation";
            case "Destroy": return "Instance destroyed";
            case "CleanUp": return "Instance cleaned up";
            case "Step":
                return tail switch
                {
                    "0" => "Every frame (Step)",
                    "1" => "Every frame (Step, after obj_time)",
                    "2" => "Every frame (Step, after physics)",
                    _ => "Every frame (Step " + tail + ")",
                };
            case "Draw":
                return tail switch
                {
                    "0" => "Every frame (Draw)",
                    "64" => "Drawing the GUI",
                    "72" => "Preparing before drawing",
                    "73" => "Preparing before drawing the GUI",
                    "74" => "Cleanup after drawing",
                    "75" => "Cleanup after drawing the GUI",
                    "76" => "Screen size changed",
                    "77" => "Window size changed",
                    "78" => "Before drawing the room",
                    "79" => "After drawing the room",
                    _ => "Draw event " + tail,
                };
            case "Alarm": return "Alarm " + tail + " fires";
            case "KeyPress": return "Pressing " + KeyName(tail) + "";
            case "KeyRelease": return "Releasing " + KeyName(tail) + "";
            case "Collision": return "Colliding with " + tail + "";
            case "Other":
                if (int.TryParse(tail, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n)
                    && OtherEvents.TryGetValue(n, out var t)) return t;
                return "User event " + tail + " (object-defined)";
            case "RoomStart": return "Room start";
            case "RoomEnd": return "Room end";
            case "GameStart": return "Game start";
            case "GameEnd": return "Game end";
            case "User":
            case "UserEvent": return "User event " + tail + " (object-defined)";
            case "Async": return "Async event (" + tail + ")";
            case "Boundary": return "Intersect boundary";
            default: return name;
        }
    }

    /// <summary>Short form (used when there is not enough room in a list).</summary>
    public static string EventShort(string? engineName)
    {
        string full = Event(engineName);
        int p = full.IndexOf('（');
        return p > 0 ? full[..p] : full;
    }

    /// <summary>Virtual key code → key name (KeyPress_90 → Z).</summary>
    public static string KeyName(string vk)
    {
        if (!int.TryParse(vk, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n)) return "Key " + vk;
        try { return ((Keys)n).ToString(); } catch { return "Key " + vk; }
    }

    /// <summary>Depth → plain words (in GM, a smaller depth draws in front).</summary>
    public static string Depth(int depth)
        => depth == 0 ? "0 (default layer)" : depth.ToString() + (depth < 0 ? " (more negative = further front)" : " (more positive = further back)");

    /// <summary>Plain-word name of an object category (reuses ObjectCategory's classification).</summary>
    public static string ObjectKind(ObjectCategory category) => ObjectCategoryInfo.DisplayName(category);

    /// <summary>Simplifies an object name for display: obj_npc_room → npc_room (prefix kept so script objects stay distinguishable).</summary>
    public static string ObjectShort(string? objName)
    {
        if (string.IsNullOrWhiteSpace(objName)) return "";
        string n = objName.Trim();
        if (n.StartsWith("obj_", StringComparison.OrdinalIgnoreCase)) return n[4..];
        return n;
    }
}
