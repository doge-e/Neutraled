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

        var safe = Safe(modId);
        var modDir = Path.Combine(modsDir, safe, string.IsNullOrWhiteSpace(author) ? "Neutraled" : author.Trim(), string.IsNullOrWhiteSpace(leaf) ? "light_battle" : leaf.Trim());
        var gmlDir = Path.Combine(modDir, "gml");
        var objDir = Path.Combine(modDir, "objects");
        var dataDir = Path.Combine(modDir, "files", "Neutraled", "light_battle");
        Directory.CreateDirectory(gmlDir);
        Directory.CreateDirectory(objDir);
        Directory.CreateDirectory(dataDir);
        foreach (var f in Directory.GetFiles(gmlDir, "ntllb_*.gml")) File.Delete(f);
        foreach (var f in Directory.GetFiles(objDir, "*.gml")) File.Delete(f);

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

        File.WriteAllText(Path.Combine(modDir, "mod.json"), BuildModJson(modId, author, leaf), new UTF8Encoding(false));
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
}
