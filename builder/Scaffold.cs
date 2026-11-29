using static Neutraled.Builder.Lang;
namespace Neutraled.Builder;

/// <summary>Mod scaffolding — one command generates a runnable mod skeleton.</summary>
public static class Scaffold
{
    public static int Create(string gameRoot, string modName, string author, string chapter)
    {
        if (string.IsNullOrWhiteSpace(modName))
        {
            Console.WriteLine(L("[错误] 请指定 mod 名字：--new-mod MyMod"));
            return 1;
        }
        var safe = new string(modName.Where(c => char.IsLetterOrDigit(c) || c == '_' || c == '-').ToArray());
        if (safe.Length == 0) safe = "MyMod";
        if (string.IsNullOrWhiteSpace(author)) author = "unknown";

        var root = Paths.NeutraledRoot(gameRoot);
        var modDir = Path.Combine(root, "mods", safe, author, chapter);
        if (Directory.Exists(modDir))
        {
            Console.WriteLine(L("[错误] 目录已存在: {0}", modDir));
            return 1;
        }

        Directory.CreateDirectory(modDir);
        Directory.CreateDirectory(Path.Combine(modDir, "gml"));
        Directory.CreateDirectory(Path.Combine(modDir, "patches"));
        Directory.CreateDirectory(Path.Combine(modDir, "hooks"));

        var modId = safe.ToLowerInvariant();
        var chDecl = chapter.StartsWith("chapter") ? ("Chapter:" + chapter.Substring(7)) : chapter;

        // ---------- mod.json ----------
        var modJson = $@"{{
  ""id"": ""{modId}"",
  ""name"": ""{safe}"",
  ""author"": ""{author}"",
  ""version"": ""1.0.0"",
  ""enabled"": true,
  ""description"": ""My first Neutraled mod"",
  ""chapters"": [""{chDecl}""],
  ""hooks"": []
}}";
        File.WriteAllText(Path.Combine(modDir, "mod.json"), modJson);

        // ---------- main.lua ----------
        var mainLua = "-- ============================================================\n" +
                      "--  " + safe + " — mod entry script\n" +
                      "--  Save and restart the game to see the changes (no redeploy needed!)\n" +
                      "-- ============================================================\n" +
                      "\n" +
                      "print(\"[" + safe + "] Hello, Neutraled!\")\n" +
                      "\n" +
                      "-- Print some game info to confirm the mod is loaded\n" +
                      "print(\"  Kristal compat layer: \" .. type(Kristal))\n" +
                      "print(\"  love bridge: \" .. type(love))\n" +
                      "\n" +
                      "-- ============ Try editing here ============\n" +
                      "-- Change the text below to your own, then restart the game and check the log\n" +
                      "print(\"  My mod is running!\")\n" +
                      "\n" +
                      "-- Tip: in game, press F2 to open the console and type help to see available commands\n";
        File.WriteAllText(Path.Combine(modDir, "main.lua"), mainLua);

        // ---------- on_frame.lua ----------
        var frameLua = "-- Runs every frame (arg is the frame number)\n" +
                       "-- Note: only called if the live mod declares \"on_frame\": \"on_frame.lua\" in scripts\n" +
                       "if arg % 300 == 0 then\n" +
                       "    print(\"[" + safe + "] frame \" .. arg)\n" +
                       "end\n";
        File.WriteAllText(Path.Combine(modDir, "on_frame.lua"), frameLua);

        // ---------- hooks/example.lua ----------
        var hookLua = "-- Hook example: intercept the game's snd_play (when a sound effect plays)\n" +
                      "-- Takes effect once declared in mod.json hooks:\n" +
                      "--   { \"script\": \"snd_play\", \"mode\": \"pre\", \"handler\": \"hooks/example.lua\" }\n" +
                      "--\n" +
                      "-- args[1] is the sound asset ID; return nil = don't take over, keep calling the original function\n" +
                      "\n" +
                      "print(\"[hook] snd_play -> \" .. tostring(args[1]))\n" +
                      "return nil\n";
        File.WriteAllText(Path.Combine(modDir, "hooks", "example.lua"), hookLua);

        // ---------- README.md ----------
        var readme = "# " + safe + "\n\n" +
                     "Your first Neutraled mod.\n\n" +
                     "## Files\n\n" +
                     "| File | Purpose |\n|---|---|\n" +
                     "| `mod.json` | Metadata. `id`/`name`/`author` are required; `hooks` declares the game functions to intercept |\n" +
                     "| `main.lua` | Entry script, runs once at startup |\n" +
                     "| `on_frame.lua` | Runs every frame (must be declared in mod.json scripts) |\n" +
                     "| `gml/` | (Optional) GML scripts to inject; **the file name must equal the function name** |\n" +
                     "| `patches/` | (Optional) game functions to replace |\n\n" +
                     "## How to run\n\n" +
                     "```powershell\n" +
                     "# Close the game yourself first (--launch errors out if the game is in use and will not kill the process for you)\n" +
                     "(close the game yourself first)\n\n" +
                     "# Deploy and launch from the Neutraled directory (default root; -Chapter chapter1 picks a chapter)\n" +
                     ".\\launch.ps1\n" +
                     "```\n\n" +
                     "## How to edit\n\n" +
                     "**Editing Lua scripts needs no redeploy** — just edit `main.lua` and restart the game.\n\n" +
                     "See the result:\n" +
                     "1. Log `%LOCALAPPDATA%\\DELTARUNE\\Neutraled\\dr-api.log` (search for `[" + safe + "]`)\n" +
                     "2. In game press **F2** to open the console and type `help` / `mods` / `version`\n\n" +
                     "## Common API\n\n" +
                     "```lua\n" +
                     "Kristal.getFlag(\"my_flag\")          -- read flag\n" +
                     "Kristal.setFlag(\"my_flag\", 1)       -- write flag\n" +
                     "Kristal.playSound(\"snd_xxx\")         -- play a sound\n" +
                     "print(\"hello\")                        -- write to the log\n" +
                     "local lib = require(\"lib.mylib\")     -- load a module\n" +
                     "```\n\n" +
                     "See `Neutraled/docs/SCRIPTING.md` for more.\n";
        File.WriteAllText(Path.Combine(modDir, "README.md"), readme);

        Console.WriteLine(L("===== mod 骨架已生成 ====="));
        Console.WriteLine(L("  目录: {0}", modDir));
        Console.WriteLine();
        Console.WriteLine(L("  生成的文件:"));
        Console.WriteLine(L("    mod.json       元数据（已填好，可直接用）"));
        Console.WriteLine(L("    main.lua       入口脚本 ← 从这里开始改"));
        Console.WriteLine(L("    on_frame.lua   每帧执行"));
        Console.WriteLine(L("    hooks/         函数 Hook 示例"));
        Console.WriteLine(L("    README.md      使用说明"));
        Console.WriteLine();
        Console.WriteLine(L("  下一步:"));
        Console.WriteLine(L("    1) 编辑 main.lua（随便改一行 print）"));
        Console.WriteLine(L("    2) 运行 Neutraled\\launch.ps1（默认 root；-Chapter chapter1 指定章节）"));
        Console.WriteLine(L("    3) 看日志里的 [") + safe + L("] 输出"));
        Console.WriteLine();
        return 0;
    }
}
