using static Neutraled.Builder.Lang;
namespace Neutraled.Builder;

/// <summary>Mod template library + IDE support (D4 / D5)</summary>
public static class Templates
{
    public sealed record Template(string Id, string Name, string Desc);

    public static readonly Template[] All = new[]
    {
        new Template("basic",    "Basic mod", "Minimal runnable skeleton"),
        new Template("dialogue", "Dialogue mod", "Show custom dialogue in-game"),
        new Template("battle",   "Battle mod", "Custom enemies and bullet patterns"),
        new Template("map",      "Map mod", "Load a Kristal-converted map and walk around"),
        new Template("skin",     "Skin mod", "Replace sprite images at runtime"),
        new Template("interop",  "Interop mod", "Export an API for other mods + listen for events"),
    };

    public static int Create(string gameRoot, string modName, string author, string chapter, string template)
    {
        var safe = new string(modName.Where(c => char.IsLetterOrDigit(c) || c == 95 || c == 45).ToArray());
        if (safe.Length == 0) safe = "MyMod";
        if (string.IsNullOrWhiteSpace(author)) author = "unknown";
        var tpl = All.FirstOrDefault(t => t.Id == template) ?? All[0];

        var root = Paths.NeutraledRoot(gameRoot);
        var modDir = Path.Combine(root, "mods", safe, author, chapter);
        if (Directory.Exists(modDir)) { Console.WriteLine(L("[错误] 目录已存在: ") + modDir); return 1; }

        foreach (var d in new[] { "", "hooks", "gml", "patches", "raw" })
            Directory.CreateDirectory(Path.Combine(modDir, d));

        var modId = safe.ToLowerInvariant();
        var chDecl = chapter.StartsWith("chapter") ? ("Chapter:" + chapter.Substring(7)) : chapter;

        var hooksLine = tpl.Id == "dialogue"
            ? "    { script: scr_text }"
            : tpl.Id == "battle"
                ? "    { script: snd_play }"
                : "";
        var extra = tpl.Id == "skin" ? "SKIN_EXTRA" : "";

        var sb = new System.Text.StringBuilder();
        sb.AppendLine("{");
        sb.AppendLine("  \"id\": \"" + modId + "\",");
        sb.AppendLine("  \"name\": \"" + safe + "\",");
        sb.AppendLine("  \"author\": \"" + author + "\",");
        sb.AppendLine("  \"version\": \"1.0.0\",");
        sb.AppendLine("  \"enabled\": true,");
        sb.AppendLine("  \"description\": \"" + tpl.Desc + "\",");
        sb.AppendLine("  \"chapters\": [\"" + chDecl + "\"],");
        sb.AppendLine("  \"scripts\": { \"on_init\": \"main.lua\" },");
        if (hooksLine != "")
        {
            sb.AppendLine("  \"hooks\": [");
            if (tpl.Id == "dialogue") sb.AppendLine("    { \"script\": \"scr_text\", \"mode\": \"pre\", \"handler\": \"hooks/text.lua\" }");
            else sb.AppendLine("    { \"script\": \"snd_play\", \"mode\": \"pre\", \"handler\": \"hooks/snd.lua\" }");
            sb.AppendLine("  ]");
        }
        else sb.AppendLine("  \"hooks\": []");
        sb.AppendLine("}");
        File.WriteAllText(Path.Combine(modDir, "mod.json"), sb.ToString());

        File.WriteAllText(Path.Combine(modDir, "main.lua"), MainLua(safe, tpl.Id));
        File.WriteAllText(Path.Combine(modDir, "README.md"), Readme(safe, tpl));
        File.WriteAllText(Path.Combine(modDir, "hooks", "snd.lua"), "-- " + safe + ": hook snd_play\nreturn nil\n");
        File.WriteAllText(Path.Combine(modDir, "hooks", "text.lua"), "-- " + safe + ": hook scr_text\nreturn nil\n");
        File.WriteAllText(Path.Combine(modDir, "hooks", "skin.lua"), "-- " + safe + ": hook draw_sprite\nreturn nil\n");

        WriteVsCodeSupport(root);

        Console.WriteLine(L("===== mod 骨架已生成 ====="));
        Console.WriteLine(L("  模板: ") + tpl.Name);
        Console.WriteLine(L("  目录: ") + modDir);
        Console.WriteLine();
        Console.WriteLine(L("  下一步: 编辑 main.lua -> 运行 Neutraled\\launch.ps1"));
        Console.WriteLine(L("  可用模板: ") + string.Join(", ", All.Select(t => t.Id)));
        return 0;
    }

    private static string MainLua(string name, string tpl)
    {
        var L = new List<string>();
        if (tpl == "dialogue")
        {
            L.Add("-- " + name + " -- dialogue mod");
            L.Add("print(\"[" + name + "] dialogue mod loaded\")");
            L.Add("");
            L.Add("function say(who, text)");
            L.Add("    local line = who .. \": \" .. text");
            L.Add("    ntl_console_log(\"[dialogue] \" .. line)");
            L.Add("    print(\"[dialogue] \" .. line)");
            L.Add("    set_global(\"ntl_say_text\", line)");
            L.Add("    set_global(\"ntl_say_frames\", 300)");
            L.Add("end");
            L.Add("");
            L.Add("say(\"Kris\", \"This is a dialogue I wrote with Neutraled.\")");
            L.Add("say(\"Susie\", \"Looks like it works.\")");
        }
        else if (tpl == "battle")
        {
            L.Add("-- " + name + " -- battle mod");
            L.Add("print(\"[" + name + "] battle mod loaded\")");
            L.Add("");
            L.Add("local Snowman, super = Class(EnemyBattler)");
            L.Add("function Snowman:init()");
            L.Add("    super.init(self)");
            L.Add("    self.name = \"Snowman\"");
            L.Add("    self.max_health = 500");
            L.Add("    self.health = 500");
            L.Add("    self.attack = 12");
            L.Add("end");
            L.Add("");
            L.Add("local e = Snowman()");
            L.Add("print(\"  enemy \" .. e.name .. \" HP=\" .. e.health)");
        }
        else if (tpl == "map")
        {
            L.Add("-- " + name + " -- map mod");
            L.Add("print(\"[" + name + "] map mod loaded\")");
            L.Add("");
            L.Add("local ok = pcall(function() ntl_player_test(\"before_palace\") end)");
            L.Add("print(\"  map load: \" .. tostring(ok))");
            L.Add("print(\"  arrow keys to move / E to interact / F2 console\")");
        }
        else if (tpl == "skin")
        {
            L.Add("-- " + name + " -- skin mod");
            L.Add("print(\"[" + name + "] skin mod loaded\")");
            L.Add("");
            L.Add("-- put a PNG in the mod directory, then replace the sprite at runtime");
            L.Add("-- ntl_sprite_replace(\"spr_kris_overworld\", __mod_dir .. \"/my_kris.png\")");
        }
        else if (tpl == "interop")
        {
            L.Add("-- " + name + " -- interop mod");
            L.Add("print(\"[" + name + "] interop mod loaded\")");
            L.Add("");
            L.Add("-- 1) Export an API");
            L.Add("function give_item(item, count)");
            L.Add("    print(\"[" + name + "] gave \" .. item .. \" x\" .. count)");
            L.Add("    return true");
            L.Add("end");
            L.Add("ntl_mod_export(\"give_item\", give_item)");
            L.Add("ntl_mod_export(\"VERSION\", \"1.0.0\")");
            L.Add("");
            L.Add("-- 2) Broadcast an event");
            L.Add("ntl_mod_emit(\"" + name + ":ready\", { version = \"1.0.0\" })");
            L.Add("");
            L.Add("-- 3) Shared bus");
            L.Add("ntl_shared_set(\"" + name + ":state\", \"running\")");
            L.Add("");
            L.Add("-- 4) Call another mod");
            L.Add("local other = ntl_mod_require(\"other.mod.id\")");
            L.Add("if other ~= nil then");
            L.Add("    print(\"  found interop target\")");
            L.Add("end");
            L.Add("");
            L.Add("-- 5) Listen for events");
            L.Add("ntl_mod_on(\"other.mod:event\", function(data)");
            L.Add("    print(\"  received: \" .. tostring(data))");
            L.Add("end)");
        }
        else
        {
            L.Add("-- " + name + " -- entry script");
            L.Add("print(\"[" + name + "] Hello, Neutraled!\")");
            L.Add("print(\"  press F2 in-game to open the console, then type help\")");
        }
        return string.Join("\n", L) + "\n";
    }

    private static string Readme(string name, Template tpl)
    {
        var L = new List<string>();
        L.Add("# " + name);
        L.Add("");
        L.Add("Template: " + tpl.Name + " -- " + tpl.Desc);
        L.Add("");
        L.Add("## Layout");
        L.Add("");
        L.Add("- mod.json  metadata + event declarations");
        L.Add("- main.lua  entry script (changes take effect after restarting the game)");
        L.Add("- hooks/    function hooks");
        L.Add("- raw/      fully replace a code block (filename = code block name)");
        L.Add("");
        L.Add("## Running");
        L.Add("");
        L.Add("    cd <the Neutraled directory under DELTARUNE>");
        L.Add("    .\\launch.ps1                 # root by default; -Chapter chapter1 selects a chapter; -NoCache clears the cache first");
        L.Add("    (if the game is running, --launch reports a lock error; close the game first)");
        L.Add("");
        L.Add("## Debugging (press F2 in-game)");
        L.Add("");
        L.Add("    help / eval 1+2 / vars / profile / mods / api snd");
        L.Add("");
        L.Add("## Mod interop");
        L.Add("");
        L.Add("    ntl_mod_export(\"my_func\", my_func)          export for others");
        L.Add("    local o = ntl_mod_require(\"other.mod\")       call another mod");
        L.Add("    ntl_mod_emit(\"myevent\", { a = 1 })          broadcast an event");
        L.Add("    ntl_mod_on(\"myevent\", function(d) end)      listen for an event");
        L.Add("    ntl_shared_set(\"key\", 123)                  shared state");
        return string.Join("\n", L) + "\n";
    }

    public static void WriteVsCodeSupport(string ntlRoot)
    {
        try
        {
            var vsc = Path.Combine(ntlRoot, ".vscode");
            Directory.CreateDirectory(vsc);

            var tasks = new List<string>();
            tasks.Add("{");
            tasks.Add("  \"version\": \"2.0.0\",");
            tasks.Add("  \"tasks\": [");
            tasks.Add("    { \"label\": \"Neutraled: Deploy and launch\", \"type\": \"shell\", \"command\": \"${workspaceFolder}/launch.ps1\" },");
            tasks.Add("    { \"label\": \"Neutraled: Lint\", \"type\": \"shell\", \"command\": \"${workspaceFolder}/gui/bin/Release/net9.0-windows/ntl-gui.exe\", \"args\": [\"--lint\"] },");
            tasks.Add("    { \"label\": \"Neutraled: Self-test\", \"type\": \"shell\", \"command\": \"${workspaceFolder}/gui/bin/Release/net9.0-windows/ntl-gui.exe\", \"args\": [\"--selftest\", \"--no-launch\"] },");
            tasks.Add("    { \"label\": \"Neutraled: Available templates\", \"type\": \"shell\", \"command\": \"${workspaceFolder}/gui/bin/Release/net9.0-windows/ntl-gui.exe\", \"args\": [\"--templates\"] }");
            tasks.Add("  ]");
            tasks.Add("}");
            File.WriteAllText(Path.Combine(vsc, "tasks.json"), string.Join("\n", tasks));

            var globals = new[]
            {
                "Kristal", "Game", "Registry", "Assets", "Mod", "Music", "Input", "Camera", "Draw", "love",
                "Class", "Object", "Sprite", "Text", "Actor", "Battler", "EnemyBattler", "PartyBattler",
                "Bullet", "Arena", "Stage", "World", "Cutscene", "Wave", "Encounter", "Shop",
                "arg", "event_arg", "args", "self",
                "ntl_mod_require", "ntl_mod_export", "ntl_mod_emit", "ntl_mod_on", "ntl_mod_list",
                "ntl_shared_set", "ntl_shared_get",
                "ntl_inst_create", "ntl_inst_destroy", "ntl_inst_set", "ntl_inst_get", "ntl_inst_find", "ntl_inst_all_objs",
                "ntl_sprite_replace", "ntl_sprite_from_file", "ntl_loop_hook",
                "ntl_player_test", "ntl_map_load", "ntl_obj_spawn", "ntl_console_log", "ntl_goto_chapter",
                "get_global", "set_global", "require_lua", "file_read", "file_write"
            };
            var setL = new List<string>();
            setL.Add("{");
            setL.Add("  \"Lua.runtime.version\": \"Lua 5.1\",");
            setL.Add("  \"Lua.diagnostics.globals\": [");
            for (int i = 0; i < globals.Length; i++)
                setL.Add("    \"" + globals[i] + "\"" + (i < globals.Length - 1 ? "," : ""));
            setL.Add("  ],");
            setL.Add("  \"files.associations\": { \"*.ntl\": \"javascript\" }");
            setL.Add("}");
            File.WriteAllText(Path.Combine(vsc, "settings.json"), string.Join("\n", setL));

            File.WriteAllText(Path.Combine(ntlRoot, "NeutraledApi.lua"), ApiStub());
        }
        catch { }
    }

    private static string ApiStub()
    {
        var L = new List<string>();
        L.Add("--- Neutraled API type definitions (editor completion only, not used at runtime)");
        L.Add("");
        L.Add("--- Get another mod's export table (cross-mod calls)");
        L.Add("--- @param modId string target mod id");
        L.Add("--- @return table|nil");
        L.Add("function ntl_mod_require(modId) end");
        L.Add("");
        L.Add("--- Export a function/constant for other mods");
        L.Add("function ntl_mod_export(name, value) end");
        L.Add("");
        L.Add("--- Broadcast a cross-mod event");
        L.Add("function ntl_mod_emit(eventName, data) end");
        L.Add("");
        L.Add("--- Listen for cross-mod events");
        L.Add("function ntl_mod_on(eventName, fn) end");
        L.Add("");
        L.Add("--- List all mods that support interop");
        L.Add("function ntl_mod_list() end");
        L.Add("");
        L.Add("--- Cross-mod shared state (write / read)");
        L.Add("function ntl_shared_set(key, value) end");
        L.Add("function ntl_shared_get(key) end");
        L.Add("");
        L.Add("--- Create an instance of any object at runtime");
        L.Add("function ntl_inst_create(objName, x, y, depth) end");
        L.Add("");
        L.Add("--- Destroy any instance");
        L.Add("function ntl_inst_destroy(inst) end");
        L.Add("");
        L.Add("--- Set/read any variable on any instance (full control)");
        L.Add("function ntl_inst_set(inst, varName, value) end");
        L.Add("function ntl_inst_get(inst, varName) end");
        L.Add("");
        L.Add("--- Find all instances of an object / list all object names in the room");
        L.Add("function ntl_inst_find(objName) end");
        L.Add("function ntl_inst_all_objs() end");
        L.Add("");
        L.Add("--- Replace a sprite at runtime / create a sprite from a PNG");
        L.Add("function ntl_sprite_replace(targetSpriteName, pngPath) end");
        L.Add("function ntl_sprite_from_file(path) end");
        L.Add("");
        L.Add("--- Hook the main loop (phase: step / draw)");
        L.Add("function ntl_loop_hook(phase, handler) end");
        L.Add("");
        L.Add("--- Load a Kristal map and place the player");
        L.Add("function ntl_player_test(mapId) end");
        L.Add("");
        L.Add("--- Write a line to the in-game console");
        L.Add("function ntl_console_log(text) end");
        return string.Join("\n", L) + "\n";
    }
}
