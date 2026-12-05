using System.Text;
using System.Text.Json;

namespace NtlMapEdit;

/// <summary>
/// Writes a self-contained light-world battle MVP mod. The runtime lives in <see cref="LightBattleRuntimeTemplates"/>
/// and is intentionally separate from the dark-world battle generator: no obj_battlecontroller / obj_encounterbasic /
/// obj_battleback, no global.darkzone, no scr_endcombat.
/// </summary>
public static class LightBattleGenerator
{
    public const string ControllerObject = "ntllb_controller";

    public const string SampleEncounterJson = """
{
  "enemies": [
    {
      "id": "dummy",
      "name": "DUMMY",
      "sprite": "spr_dummymonster",
      "hp": 30,
      "at": 4,
      "df": 0,
      "mercyMax": 30,
      "weakness": "fight",
      "resist": "",
      "nonLethal": true,
      "states": ["CHECKED", "PLEASED"],
      "intro": "* A patient training dummy blocks the way.",
      "spareText": "* The dummy waves goodbye. You both learned something.",
      "defeatText": "* The dummy falls over, still smiling.",
      "acts": [
        { "id": "check", "name": "Check", "condition": "always", "text": "* DUMMY - AT 4 DF 0. A patient training dummy.", "mercy": 10, "state": "CHECKED" },
        { "id": "compliment", "name": "Compliment", "condition": "mercy_at_least:10", "text": "* You compliment the dummy. It seems pleased.", "mercy": 15, "state": "PLEASED", "setFlag": 12 }
      ]
    }
  ],
  "attacks": [
    {
      "id": "dummy_rain",
      "soulDuration": 240,
      "bulletEvery": 30,
      "bulletCount": 2,
      "bulletSpeed": 3,
      "bulletDamage": 1,
      "pattern": "rain",
      "waves": [
        { "at": 0, "count": 2, "pattern": "rain", "speed": 3, "damage": 1 },
        { "at": 120, "count": 3, "pattern": "rain", "speed": 4, "damage": 1 }
      ]
    },
    {
      "id": "dummy_side",
      "soulDuration": 180,
      "bulletEvery": 25,
      "bulletCount": 2,
      "bulletSpeed": 4,
      "bulletDamage": 1,
      "pattern": "side",
      "waves": [
        { "at": 0, "count": 2, "pattern": "side", "speed": 4, "damage": 1 }
      ]
    }
  ],
  "encounters": [
    {
      "id": "lw_dummy",
      "name": "Light World Dummy",
      "enabled": true,
      "enemy": "dummy",
      "playerName": "KRIS",
      "lv": 1,
      "enemyName": "DUMMY",
      "enemySprite": "spr_dummymonster",
      "enemyHp": 30,
      "enemyAt": 4,
      "enemyDf": 0,
      "mercyMax": 30,
      "playerAttack": 5,
      "playerDefense": 0,
      "enemyWeakness": "fight",
      "enemyResist": "",
      "enemyNonLethal": true,
      "fleeLocked": false,
      "specialEnd": "* The dummy waves goodbye. You both learned something.",
      "acts": [
        { "id": "check", "name": "Check", "condition": "always", "text": "* DUMMY - AT 4 DF 0. A patient training dummy.", "mercy": 10, "state": "CHECKED" },
        { "id": "compliment", "name": "Compliment", "condition": "mercy_at_least:10", "text": "* You compliment the dummy. It seems pleased.", "mercy": 15, "state": "PLEASED", "setFlag": 12 }
      ],
      "items": [
        { "id": "pie", "name": "Pie", "heal": 10, "count": 2 }
      ],
      "victoryMessage": "* You won! The light world is still here.",
      "defeatMessage": "* You lost... but the light world is still here.",
      "soulMode": "red",
      "soulSpeed": 3.5,
      "soulRadius": 6,
      "soulInv": 45,
      "soulDuration": 240,
      "bulletEvery": 30,
      "bulletCount": 2,
      "bulletSpeed": 3,
      "bulletDamage": 1,
      "bulletPattern": "rain",
      "trigger": {
        "room": "room_town_school",
        "x": 320,
        "y": 240,
        "radius": 72,
        "mode": "interact",
        "once": true
      },
      "turns": [
        { "message": "* The dummy blocks the way.", "attack": "dummy_rain" },
        { "message": "* The dummy is still standing there.", "attack": "dummy_side" }
      ]
    }
  ]
}
""";

    public static GenerateResult GenerateSample(string modsDir, string modId = "light.demo", string author = "Neutraled", string leaf = "light_battle")
        => Generate(SampleEncounterJson, modsDir, modId, author, leaf);

    public static GenerateResult Generate(string encounterJson, string modsDir, string modId = "light.demo", string author = "Neutraled", string leaf = "light_battle")
    {
        if (string.IsNullOrWhiteSpace(encounterJson)) throw new ArgumentException("encounter JSON is empty", nameof(encounterJson));
        using var doc = JsonDocument.Parse(encounterJson);
        var compact = JsonSerializer.Serialize(doc.RootElement);
        if (compact.Contains('\n') || compact.Contains('\r'))
            compact = compact.Replace("\r", " ").Replace("\n", " ");

        // modId / author / leaf are single directory segments below modsDir. They are validated (never silently
        // rewritten) so a caller cannot leave modsDir through "..", an absolute path, a separator or a device name.
        // Empty values keep the historical defaults; modId keeps its historical directory spelling through Safe().
        var modIdSegment = ValidateSegment("modId", modId, "light.demo", modId: true);
        var authorSegment = ValidateSegment("author", author, "Neutraled", modId: false);
        var leafSegment = ValidateSegment("leaf", leaf, "light_battle", modId: false);
        if (string.IsNullOrWhiteSpace(modsDir)) throw new ArgumentException("mods directory is empty", nameof(modsDir));

        string root;
        try { root = Path.GetFullPath(modsDir); }
        catch (Exception ex) { throw new ArgumentException("mods directory is not a valid path: " + ex.Message, nameof(modsDir)); }
        if (File.Exists(root)) throw new ArgumentException("mods directory points at a file: " + root, nameof(modsDir));

        var safe = Safe(modIdSegment);
        var modDir = Path.Combine(root, safe, authorSegment, leafSegment);
        EnsureContained(root, modDir);

        var gmlDir = Path.Combine(modDir, "gml");
        var objDir = Path.Combine(modDir, "objects");
        var dataDir = Path.Combine(modDir, "files", "Neutraled", "light_battle");
        Directory.CreateDirectory(gmlDir);
        Directory.CreateDirectory(objDir);
        Directory.CreateDirectory(dataDir);
        // A pre-existing junction or symbolic link inside the mod directory would redirect the writes below to
        // a directory outside modsDir; refuse before the first file is touched.
        foreach (var dir in new[] { gmlDir, objDir, dataDir })
            EnsureNoReparsePoints(root, dir);

        // Ownership: replace only the files this generator wrote before. A mod author may keep other scripts in
        // gml/ or objects/ (including names that merely look generated); those stay untouched.
        var ownedGml = OwnedGmlFiles();
        foreach (var f in Directory.GetFiles(gmlDir, "*.gml"))
            if (ownedGml.Contains(Path.GetFileName(f))) File.Delete(f);

        var result = new GenerateResult { ModDir = modDir };

        foreach (var kv in LightBattleRuntimeTemplates.Files)
        {
            File.WriteAllText(Path.Combine(gmlDir, kv.Key + ".gml"), kv.Value, new UTF8Encoding(false));
            result.GmlFiles++;
        }

        var embedded = compact.Replace("\\", "\\\\").Replace("\"", "\\\"");
        var main = new StringBuilder();
        main.AppendLine("/// Light-world battle MVP entry point: Neutraled runs it once at startup.");
        main.AppendLine("/// This runtime is independent of the dark-world battle objects; the encounter JSON is embedded here.");
        main.AppendLine("ntllb_init(\"" + embedded + "\");");
        File.WriteAllText(Path.Combine(gmlDir, "main.gml"), main.ToString(), new UTF8Encoding(false));
        result.GmlFiles++;

        var events = new (string Path, string Body)[]
        {
            ("objects/gml_Object_" + ControllerObject + "_Create_0.gml", "ntllb_controller_create();\n"),
            ("objects/gml_Object_" + ControllerObject + "_Step_0.gml", "ntllb_controller_step();\n"),
            ("objects/gml_Object_" + ControllerObject + "_Draw_0.gml", "ntllb_controller_draw();\n"),
            ("objects/gml_Object_ntllb_soul_Create_0.gml", "ntllb_soul_create();\n"),
            ("objects/gml_Object_ntllb_soul_Step_0.gml", "ntllb_soul_step();\n"),
            ("objects/gml_Object_ntllb_soul_Draw_0.gml", "ntllb_soul_draw();\n"),
            ("objects/gml_Object_ntllb_bullet_Create_0.gml", "ntllb_bullet_create();\n"),
            ("objects/gml_Object_ntllb_bullet_Step_0.gml", "ntllb_bullet_step();\n"),
            ("objects/gml_Object_ntllb_bullet_Draw_0.gml", "ntllb_bullet_draw();\n"),
        };
        foreach (var (rel, body) in events)
        {
            var full = Path.Combine(modDir, rel.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, body, new UTF8Encoding(false));
            result.ObjectFiles++;
        }

        File.WriteAllText(Path.Combine(modDir, "mod.json"), BuildModJson(modIdSegment, authorSegment, leafSegment), new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(dataDir, "encounter.json"),
            JsonSerializer.Serialize(doc.RootElement, new JsonSerializerOptions { WriteIndented = true }) + "\n",
            new UTF8Encoding(false));
        result.DataFiles++;

        File.WriteAllText(Path.Combine(modDir, "README.md"), BuildReadme(modId), new UTF8Encoding(false));
        return result;
    }

    private static string BuildModJson(string modId, string author, string leaf)
    {
        var sb = new StringBuilder();
        sb.AppendLine("{");
        sb.AppendLine("  \"id\": " + JsonStr(modId) + ",");
        sb.AppendLine("  \"name\": \"Light World Battle MVP\",");
        sb.AppendLine("  \"author\": " + JsonStr(string.IsNullOrWhiteSpace(author) ? "Neutraled" : author) + ",");
        sb.AppendLine("  \"version\": \"1.0.0\",");
        sb.AppendLine("  \"enabled\": true,");
        sb.AppendLine("  \"description\": \"Light-world battle runtime MVP (independent state machine, four commands, light-world restore)\",");
        sb.AppendLine("  \"main\": \"main\",");
        sb.AppendLine("  \"objects\": [");
        AppendObject(sb, ControllerObject, -10000, false);
        AppendObject(sb, "ntllb_soul", -9999, false);
        AppendObject(sb, "ntllb_bullet", -9998, true);
        sb.AppendLine("  ]");
        sb.AppendLine("}");
        return sb.ToString();
    }

    private static void AppendObject(StringBuilder sb, string name, int depth, bool last)
    {
        sb.AppendLine("    {");
        sb.AppendLine("      \"name\": " + JsonStr(name) + ",");
        sb.AppendLine("      \"events\": [");
        sb.AppendLine("        { \"type\": \"Create\", \"subtype\": 0, \"file\": " + JsonStr("objects/gml_Object_" + name + "_Create_0.gml") + " },");
        sb.AppendLine("        { \"type\": \"Step\", \"subtype\": 0, \"file\": " + JsonStr("objects/gml_Object_" + name + "_Step_0.gml") + " },");
        sb.AppendLine("        { \"type\": \"Draw\", \"subtype\": 0, \"file\": " + JsonStr("objects/gml_Object_" + name + "_Draw_0.gml") + " }");
        sb.AppendLine("      ],");
        sb.AppendLine("      \"visible\": true,");
        sb.AppendLine("      \"solid\": false,");
        sb.AppendLine("      \"persistent\": false,");
        sb.AppendLine("      \"depth\": " + depth.ToString(System.Globalization.CultureInfo.InvariantCulture));
        sb.AppendLine(last ? "    }" : "    },");
    }

    private static string BuildReadme(string modId)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# Light World Battle MVP");
        sb.AppendLine();
        sb.AppendLine("Generated by Neutraled Creator Studio (Task 78).");
        sb.AppendLine();
        sb.AppendLine("- mod id: " + modId);
        sb.AppendLine("- Runtime: gml/ntllb_*.gml; encounter config: gml/main.gml (embedded JSON), readable copy at files/Neutraled/light_battle/encounter.json");
        sb.AppendLine("- Objects: " + ControllerObject + " (Create / Step / Draw), ntllb_soul (standard red SOUL) and ntllb_bullet (basic bullet). The runtime does not create or replace any dark-world battle object.");
        sb.AppendLine("- Four commands: FIGHT / ACT / ITEM / MERCY. FIGHT uses a moving timing bar and target phase; ACT is data-driven; ITEM heals and consumes a session inventory; MERCY supports spare and flee.");
        sb.AppendLine("- Enemy turn: the controller starts a timed SOUL phase in the battle box, spawns basic bullets, applies contact damage with invincibility frames, then returns to the command menu.");
        sb.AppendLine("- Data: top-level enemies / attacks / encounters. A turn may name an attack id, and an attack may list timed waves with its own bullet sprite, count, speed and damage.");
        sb.AppendLine();
        sb.AppendLine("## Usage");
        sb.AppendLine();
        sb.AppendLine("1. Put this directory under Neutraled/mods/<mod>/<author>/<leaf>/.");
        sb.AppendLine("2. Deploy with ntl-gui.exe --deploy-all --force (or --launch <leaf>).");
        sb.AppendLine("3. In game press F2 and run 'lightbattle list', 'lightbattle start lw_dummy', or 'lightbattle stop'.");
        sb.AppendLine("4. A trigger with mode=interact starts the encounter inside its radius when Z/Enter is pressed; mode=auto starts on entry.");
        sb.AppendLine("5. Optional trigger.condition supports flag:N, notflag:N, room:<name>, hp_below:P and hp_at_least:P separated by semicolons. Unknown tokens fail closed.");
        sb.AppendLine();
        sb.AppendLine("## Script API");
        sb.AppendLine();
        sb.AppendLine("The runtime installs a global LightBattle struct. The same operations are also available as ntllb_* scripts for older GML callers.");
        sb.AppendLine();
        sb.AppendLine("    LightBattle.start(\"lw_dummy\");");
        sb.AppendLine("    var state = LightBattle.get_state();");
        sb.AppendLine("    LightBattle.on(\"victory\", function(_event) { ntl_log(\"demo\", \"won \" + _event.id); });");
        sb.AppendLine("    LightBattle.register_enemy(\"{...enemy json...}\");");
        sb.AppendLine("    LightBattle.register_attack(\"{...attack json...}\");");
        sb.AppendLine("    LightBattle.end(2);");
        sb.AppendLine();
        sb.AppendLine("Callbacks: start, victory, defeat, fled, spared, end. The host does not wrap callback bodies in a try/catch; a callback that throws can abort the calling frame.");
        sb.AppendLine();
        sb.AppendLine("The battle keeps the current light-world room visible (dim overlay, no black battle background), hides the player only while the controller is alive, and restores position / visibility / global.interact on finish.");
        sb.AppendLine("The dark world is refused at runtime (global.darkzone == 1) and keeps the vanilla battle system.");
        return sb.ToString();
    }

    private static string JsonStr(string s) =>
        "\"" + (s ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n").Replace("\r", "") + "\"";

    private static string Safe(string id)
    {
        var sb = new StringBuilder();
        foreach (var ch in (id ?? "").ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(ch)) sb.Append(ch);
            else if (ch == '_' || ch == '-' || ch == '.') sb.Append(ch == '-' ? '_' : ch);
        }
        var s = sb.ToString().Trim('_', '.');
        if (s.Length == 0) s = "light.demo";
        return s;
    }

    // Characters Windows rejects in a file or directory name (separators are checked separately).
    private static readonly char[] WindowsInvalidFileNameChars = { '<', '>', ':', '"', '|', '?', '*' };

    /// <summary>
    /// Validates one directory segment (modId / author / leaf). Absolute paths, separators, "." and "..",
    /// Windows-invalid characters, control characters, trailing dots/spaces and reserved device names are
    /// rejected with an <see cref="ArgumentException"/>; empty input keeps the documented default.
    /// </summary>
    private static string ValidateSegment(string parameter, string? value, string fallback, bool modId)
    {
        if (string.IsNullOrWhiteSpace(value)) return fallback;
        var segment = value.Trim();
        if (segment.Length == 0) throw new ArgumentException(parameter + " is empty", parameter);
        if (segment.Length > 255) throw new ArgumentException(parameter + " is longer than 255 characters", parameter);
        if (segment == "." || segment == "..")
            throw new ArgumentException(parameter + " must be a plain directory name, not '" + segment + "'", parameter);
        if (Path.IsPathRooted(segment))
            throw new ArgumentException(parameter + " must be a relative segment, not an absolute path", parameter);
        foreach (var ch in segment)
        {
            if (char.IsControl(ch))
                throw new ArgumentException(parameter + " contains a control character", parameter);
            if (ch == '/' || ch == '\\' || Array.IndexOf(WindowsInvalidFileNameChars, ch) >= 0)
                throw new ArgumentException(parameter + " must not contain a path separator or a Windows-invalid file name character", parameter);
        }
        if (segment.EndsWith(".", StringComparison.Ordinal) || segment.EndsWith(" ", StringComparison.Ordinal))
            throw new ArgumentException(parameter + " must not end with a dot or a space", parameter);
        if (IsReservedDeviceName(segment))
            throw new ArgumentException(parameter + " is a reserved Windows device name", parameter);
        if (modId && !IsModIdSegment(segment))
            throw new ArgumentException(parameter + " may only contain ASCII letters, digits, '.', '_' and '-' and must not start or end with a separator character", parameter);
        return segment;
    }

    private static bool IsModIdSegment(string segment)
    {
        foreach (var ch in segment)
        {
            var ok = (ch >= 'a' && ch <= 'z') || (ch >= 'A' && ch <= 'Z') || (ch >= '0' && ch <= '9')
                     || ch == '.' || ch == '_' || ch == '-';
            if (!ok) return false;
        }
        return segment[0] != '.' && segment[0] != '_' && segment[0] != '-'
            && segment[segment.Length - 1] != '.' && segment[segment.Length - 1] != '_' && segment[segment.Length - 1] != '-';
    }

    private static bool IsReservedDeviceName(string segment)
    {
        int dot = segment.IndexOf('.');
        string stem = dot >= 0 ? segment.Substring(0, dot) : segment;
        if (stem.Length == 0) return false;
        string upper = stem.ToUpperInvariant();
        if (upper == "CON" || upper == "PRN" || upper == "AUX" || upper == "NUL") return true;
        if (upper.Length == 4
            && (upper.StartsWith("COM", StringComparison.Ordinal) || upper.StartsWith("LPT", StringComparison.Ordinal)))
        {
            char digit = upper[3];
            return digit >= '1' && digit <= '9';
        }
        return false;
    }

    /// <summary>
    /// Final safety net: the resolved mod directory must be a proper descendant of modsDir. This uses
    /// <see cref="Path.GetRelativePath(string, string)"/> rather than a string prefix test, and refuses to
    /// generate through an existing reparse point (junction / symbolic link).
    /// </summary>
    private static void EnsureContained(string rootFull, string modDirFull)
    {
        var relative = Path.GetRelativePath(rootFull, modDirFull);
        bool escapes = Path.IsPathRooted(relative)
            || relative.Equals("..", StringComparison.Ordinal)
            || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            || relative.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal);
        if (escapes || relative.Equals(".", StringComparison.Ordinal))
            throw new ArgumentException("the generated mod directory must be inside modsDir (resolved: " + modDirFull + ")");
        EnsureNoReparsePoints(rootFull, modDirFull);
    }

    private static void EnsureNoReparsePoints(string rootFull, string modDirFull)
    {
        string? current = modDirFull;
        while (current != null && !PathEquals(rootFull, current))
        {
            if (Directory.Exists(current))
            {
                var attributes = File.GetAttributes(current);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    throw new ArgumentException("refusing to generate through a reparse point (junction or symbolic link): " + current);
            }
            else if (File.Exists(current))
            {
                throw new ArgumentException("a file already exists where a directory is required: " + current);
            }
            current = Path.GetDirectoryName(current);
        }
    }

    private static bool PathEquals(string a, string b) =>
        string.Equals(a, b, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    /// <summary>Files this generator owns inside gml/ (exact names; nothing else is deleted or replaced).</summary>
    private static HashSet<string> OwnedGmlFiles()
    {
        var owned = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "main.gml" };
        foreach (var key in LightBattleRuntimeTemplates.Files.Keys) owned.Add(key + ".gml");
        return owned;
    }
}
