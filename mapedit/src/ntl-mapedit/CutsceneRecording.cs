using System.Globalization;

namespace NtlMapEdit;

/// <summary>
/// Parses the pipe-delimited text exported by in-game recording (written by record stop in the generated mod):
///   #ntlb-record 1
///   room|room_krisroom
///   move|player|24|120|240
///   face|player|down
///   action|player|spr_kris_d|0
///   text|<one line of dialogue>
/// One step per line; MER's cutscene editor appends it as a CutsceneStep via the "import in-game recording..." menu item.
/// </summary>
public static class CutsceneRecording
{
    public sealed class Result
    {
        public string Room { get; set; } = "";
        public List<CutsceneStep> Steps { get; set; } = new();
        public List<string> Warnings { get; set; } = new();
    }

    /// <summary>Default export location for the generated mod (program_directory = game root).</summary>
    public static string? DefaultPath()
    {
        var root = FileRole.FindGameRoot();
        if (string.IsNullOrWhiteSpace(root)) return null;
        var p = Path.Combine(root, "Neutraled", "logs", "recorded-cutscene.txt");
        return File.Exists(p) ? p : null;
    }

    public static Result Parse(string text)
    {
        var result = new Result();
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal)) continue;
            var parts = line.Split('|');
            if (parts.Length < 2)
            {
                result.Warnings.Add("Ignoring unrecognized line: " + line);
                continue;
            }
            var kind = parts[0].Trim().ToLowerInvariant();
            if (kind == "room")
            {
                if (!result.Room.Equals(parts[1], StringComparison.OrdinalIgnoreCase))
                    result.Room = parts[1].Trim();
                continue;
            }
            if (kind == "text")
            {
                var msg = line.Length > 5 ? line.Substring(5) : "";
                msg = msg.Replace("¦", "|").Replace("\\n", "\n");
                result.Steps.Add(new CutsceneStep
                {
                    Kind = "dialogue",
                    Actor = "player",
                    Frames = 30,
                    Lines = msg.Split('\n').ToList(),
                });
                continue;
            }
            if (parts.Length < 3)
            {
                result.Warnings.Add("Ignoring line with too few fields: " + line);
                continue;
            }
            var actor = parts[1].Trim();
            if (actor.Length == 0) actor = "player";
            switch (kind)
            {
                case "move":
                {
                    var frames = ParseInt(parts, 2, 30);
                    var x = ParseDouble(parts, 3, 0);
                    var y = ParseDouble(parts, 4, 0);
                    result.Steps.Add(new CutsceneStep
                    {
                        Kind = "move", Actor = actor, Frames = Math.Clamp(frames, 1, 600), X = x, Y = y,
                    });
                    break;
                }
                case "face":
                    result.Steps.Add(new CutsceneStep
                    {
                        Kind = "face", Actor = actor, Frames = 1,
                        Direction = parts[2].Trim().ToLowerInvariant() is "down" or "right" or "up" or "left"
                            ? parts[2].Trim().ToLowerInvariant() : "down",
                    });
                    break;
                case "action":
                {
                    var sprite = parts[2].Trim();
                    var idx = parts.Length > 3 ? ParseInt(parts, 3, 0) : 0;
                    result.Steps.Add(new CutsceneStep
                    {
                        Kind = "action", Actor = actor, Frames = 30,
                        Sprite = sprite, ImageIndex = idx,
                    });
                    break;
                }
                case "wait":
                    result.Steps.Add(new CutsceneStep
                    {
                        Kind = "wait", Actor = actor,
                        Frames = Math.Clamp(ParseInt(parts, 2, 30), 1, 600),
                    });
                    break;
                default:
                    result.Warnings.Add("Ignoring unknown step: " + line);
                    break;
            }
        }
        return result;
    }

    private static int ParseInt(string[] parts, int i, int fallback)
    {
        if (i >= parts.Length) return fallback;
        return int.TryParse(parts[i].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : fallback;
    }

    private static double ParseDouble(string[] parts, int i, double fallback)
    {
        if (i >= parts.Length) return fallback;
        return double.TryParse(parts[i].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : fallback;
    }
}
