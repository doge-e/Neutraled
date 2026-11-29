using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using static Neutraled.Builder.Lang;

namespace Neutraled.Builder;

/// <summary>Kristal (a Lua mod framework) → Neutraled mod conversion.
///
/// Kristal mod layout: mod.json (idempotent metadata) + mod.lua (entry point) + assets/{sprites,sounds} + scripts/{battle,world,data}
/// Key mappings:
///   id/name/version  → Neutraled mod metadata
///   chapter          → base chapter (Neutraled's mods/&lt;name&gt;/&lt;author&gt;/chapterN/)
///   whole mod        → registered by default as ~Chapter:N:name (a parallel timeline, since a Kristal mod is standalone content)
///   assets/sprites   → Neutraled sprite pack (single-frame PNG → JSON)
///   assets/sounds    → Neutraled sound pack
///   scripts/*.lua    → cannot be converted automatically (different language); listed in the conversion report for manual migration by the developer
/// </summary>
public static class KristalImport
{
    public static int Import(string gameRoot, string kristalDir, string? overrideName = null,
        string? overrideAuthor = null, bool timeline = true)
    {
        if (!Directory.Exists(kristalDir)) { Paths.Log(L("  [错误] 目录不存在: {0}", kristalDir)); return 1; }

        // 1) Read mod.json (Kristal uses JSON with comments)
        var modJsonPath = Path.Combine(kristalDir, "mod.json");
        if (!File.Exists(modJsonPath))
        {
            bool plugin = Directory.Exists(Path.Combine(kristalDir, "scripts")) || Directory.Exists(Path.Combine(kristalDir, "assets"));
            if (plugin)
            {
                Paths.Log(L("  [无法独立转换] 这是 Kristal **插件型 mod**（只有 scripts/ + assets/，没有 mod.json）"));
                Paths.Log(L("     它必须挂在某个 Kristal 项目下运行（项目的 mod.json 决定 chapter/map/party）。"));
                Paths.Log(L("     可行路径："));
                Paths.Log(L("       1) 放进某个 Kristal 项目的 mods/ 目录，然后对**那个项目**跑 --import-kristal"));
                Paths.Log(L("       2) 想做成 Neutraled 独立章节，需要项目级 data.win（Kristal 主引擎尚未移植）"));
            }
            else
            {
                Paths.Log(L("  [错误] 缺少 mod.json: {0}", modJsonPath));
            }
            return 1;
        }

        JsonNode? root;
        try
        {
            var raw = File.ReadAllText(modJsonPath);
            raw = SanitizeJson(raw);

            var opts = new JsonDocumentOptions { AllowTrailingCommas = true };
            using var doc = JsonDocument.Parse(raw, opts);
            root = JsonNode.Parse(doc.RootElement.GetRawText());
        }
        catch (Exception ex) { Paths.Log(L("  [错误] mod.json 解析失败: {0}", ex.Message)); return 1; }
        if (root == null) { Paths.Log(L("  [错误] mod.json 为空")); return 1; }

        string S(string key, string fallback = "")
        {
            var v = root[key];
            if (v == null) return fallback;
            var s = v.ToString().Trim().Trim('"');
            // Placeholders like {id}/{name} in the Kristal template are treated as empty
            if (s.StartsWith("{") && s.EndsWith("}")) return fallback;
            return string.IsNullOrWhiteSpace(s) ? fallback : s;
        }
        int I(string key, int fallback)
        {
            var v = root[key];
            if (v == null) return fallback;
            var s = v.ToString().Trim();
            if (s.StartsWith("{") && s.EndsWith("}")) return fallback;
            return int.TryParse(s, out var i) ? i : fallback;
        }

        var dirName = Path.GetFileName(kristalDir.TrimEnd('\\', '/'));
        var modName = overrideName ?? S("name", dirName);
        var author = overrideAuthor ?? S("authors", S("author", "unknown"));
        var version = S("version", "1.0.0").TrimStart('v', 'V');
        var chapterOrder = I("chapter", 1);
        if (chapterOrder < 1 || chapterOrder > 7) chapterOrder = 1;
        var startMap = S("map", "");

        Paths.Log(L("  Kristal mod: {0} v{1}  基底章节 {2}  起始地图 {3}", modName, version, chapterOrder, startMap));

        // 2) Output directory (Neutraled's unified layout)
        var neutraled = Paths.NeutraledRoot(gameRoot);
        var modDir = Path.Combine(neutraled, "mods", Mods.Sanitize(modName), Mods.Sanitize(author),
                                  "chapter" + chapterOrder);
        Directory.CreateDirectory(modDir);

        // 3) Asset conversion
        int spriteCount = ConvertSprites(kristalDir, modDir);
        int soundCount = ConvertSounds(kristalDir, modDir);
        int fileCount = CopyMiscFiles(kristalDir, modDir);

        // 3.5) External launch registration
        //   A Kristal project is a **LÖVE project** (main.lua + conf.lua + data/), with no GameMaker data.win at all,
        //   so it cannot be loaded inside the DELTARUNE runtime. Rather than porting the engine, register it as an "external chapter":
        //   selecting it in chapter selection → Neutraled quits the game → the Kristal engine is launched to run this project.
        //   This way **plugin loading / save handling / completion checks are all native Kristal behavior**, none of which has to be emulated.
        var engine = FindKristalEngine(gameRoot);
        var love = FindLove(gameRoot, engine);
        ModExternal? ext = null;
        if (timeline && engine != null && love != null)
        {
            CopyDir(kristalDir, Path.Combine(modDir, "kristal"));   // keep the original project (self-contained, can be moved)
            ext = new ModExternal
            {
                Exe = love,
                Args = engine,
                Cwd = engine,
                Project = "kristal",
                EngineMods = Path.Combine(engine, "mods"),
                ModName = Mods.Sanitize(modName)
            };
            Paths.Log(L("  [外部章节] 已登记：选中该章节 → 退出游戏并启动 {0}（引擎 {1}）", Path.GetFileName(love), Path.GetFileName(engine)));
        }
        else if (timeline)
        {
            Paths.Log(L("  [提示] 没找到 Kristal 引擎或 LÖVE 运行时，无法登记为外部章节"));
            Paths.Log(L("         → 放一份 Kristal 到 <游戏根>\\Kristal-main，把 love.exe 放进 <游戏根>\\Kristal-main\\ 或 Neutraled\\tools\\love\\"));
        }

        // 4) Generate mod.json
        // A standalone chapter (~Chapter:N:name) **must ship its own data.win**, otherwise every deploy reports "parallel timeline is missing its own data".
        // The main Kristal engine has not been ported → converted output usually has no data; in that case mark the mod **disabled**
        // so it stops being a landmine that errors every day, while its assets (sprites/sounds) remain usable and can be layered onto another base.
        var dataDir = Path.Combine(modDir, "data");
        bool hasOwnData = Directory.Exists(dataDir)
                          && Directory.GetFiles(dataDir, "*.win", SearchOption.AllDirectories).Length > 0;
        var chapterSpec = (timeline ? "~Chapter:" : "Chapter:") + chapterOrder + ":" + modName;
        var modEntry = new JsonObject
        {
            ["id"] = "kristal." + Mods.Sanitize(modName),
            ["name"] = modName,
            ["author"] = author,
            ["version"] = version,
            ["enabled"] = hasOwnData || ext != null,   // an external chapter does not need its own data
            ["chapters"] = new JsonArray { chapterSpec },
            ["dependencies"] = new JsonArray(),
            ["api"] = new JsonObject
            {
                ["ns"] = Mods.Sanitize(modName),
                ["functions"] = new JsonArray(),
                ["constants"] = new JsonArray()
            }
        };
        if (ext != null)
        {
            modEntry["kristal_external"] = new JsonObject
            {
                ["exe"] = ext.Exe,
                ["args"] = ext.Args,
                ["cwd"] = ext.Cwd,
                ["project"] = ext.Project,
                ["engine_mods"] = ext.EngineMods,
                ["mod_name"] = ext.ModName
            };
        }
        File.WriteAllText(Path.Combine(modDir, "mod.json"),
            modEntry.ToJsonString(new JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            }));

        // 5) Conversion report
        var report = new StringBuilder();
        report.AppendLine("===== Kristal → Neutraled Conversion Report =====");
        report.AppendLine($"Source: {kristalDir}");
        report.AppendLine($"Output: {modDir}");
        report.AppendLine();
        report.AppendLine($"[Metadata] name={modName}  author={author}  version={version}");
        report.AppendLine($"[Chapter]   declared as {chapterSpec}");
        report.AppendLine($"         meaning: {(timeline ? "parallel timeline of chapter " + chapterOrder + " (players can enter it independently)" : "modifies chapter " + chapterOrder)}");
        if (!string.IsNullOrEmpty(startMap)) report.AppendLine($"[Start Map] {startMap} (Kristal maps must be migrated to GML rooms manually)");
        report.AppendLine();
        report.AppendLine($"[Assets] sprites: {spriteCount} / sounds: {soundCount} / other files: {fileCount}");
        if (!hasOwnData)
        {
            report.AppendLine();
            report.AppendLine("[Disabled] This conversion output **has no bundled data.win** (the Kristal main engine is not ported → it cannot run as a standalone chapter).");
            report.AppendLine("         The enabled flag in mod.json was set to false so that each deployment no longer reports that the parallel timeline is missing its bundled data.");
            report.AppendLine("         The assets have already been converted: you can stack them onto another base as an asset pack, or add a bundled data.win and then enable it.");
        }
        report.AppendLine();
        report.AppendLine("[Parts that need manual migration]");
        foreach (var lua in Directory.Exists(Path.Combine(kristalDir, "scripts"))
                     ? Directory.GetFiles(Path.Combine(kristalDir, "scripts"), "*.lua", SearchOption.AllDirectories)
                     : Array.Empty<string>())
            report.AppendLine("  - " + Path.GetRelativePath(kristalDir, lua));
        if (File.Exists(Path.Combine(kristalDir, "mod.lua"))) report.AppendLine("  - mod.lua (entry point)");
        report.AppendLine();
        report.AppendLine("Lua scripts cannot be converted to GML/NTL Script automatically (different languages). Suggestions:");
        report.AppendLine("  1. Read the script logic and reimplement the same behavior with Neutraled live scripts (.ntl)");
        report.AppendLine("  2. Data-like content (characters/items/maps) can be driven by JSON data");
        report.AppendLine("  3. Assets (sprites/sounds) are already converted and can be used in the game directly");
        File.WriteAllText(Path.Combine(modDir, "CONVERSION.txt"), report.ToString(), Encoding.UTF8);

        Paths.Log(L("  已生成 Neutraled mod: {0}", modDir));
        Paths.Log(L("    章节声明: {0}", chapterSpec));
        Paths.Log(L("    资源: 精灵 {0} / 声音 {1} / 其它 {2}", spriteCount, soundCount, fileCount));
        Paths.Log(L("    转换报告: {0}", Path.Combine(modDir, "CONVERSION.txt")));
        return 0;
    }

    /// <summary>Normalizes Kristal-style JSON (with // and /* */ comments, trailing commas, and unquoted placeholders) into standard JSON.</summary>
    private static string SanitizeJson(string text)
    {
        // 1) Strip comments character by character (skipping the inside of strings)
        var sb = new StringBuilder(text.Length);
        bool inStr = false, esc = false, inLine = false, inBlock = false;
        for (int i = 0; i < text.Length; i++)
        {
            var c = text[i];
            var next = i + 1 < text.Length ? text[i + 1] : '\0';

            if (inLine) { if (c == '\n') { inLine = false; sb.Append(c); } continue; }
            if (inBlock) { if (c == '*' && next == '/') { inBlock = false; i++; } continue; }
            if (inStr)
            {
                sb.Append(c);
                if (esc) esc = false;
                else if (c == '\\') esc = true;
                else if (c == '"') inStr = false;
                continue;
            }
            if (c == '"') { inStr = true; sb.Append(c); continue; }
            if (c == '/' && next == '/') { inLine = true; i++; continue; }
            if (c == '/' && next == '*') { inBlock = true; i++; continue; }
            sb.Append(c);
        }
        var s = sb.ToString();

        // 2) Unquoted placeholder {xxx} → numeric 0; quoted {xxx} → emptied
        s = System.Text.RegularExpressions.Regex.Replace(s, @":\s*\{(\w+)\}", ": 0");
        s = System.Text.RegularExpressions.Regex.Replace(s, @"\{(\w+)\}", "");

        // 3) Remove trailing commas in objects/arrays
        s = System.Text.RegularExpressions.Regex.Replace(s, @",\s*([}\]])", "$1");
        return s;
    }

    /// <summary>assets/sprites/**/*.png → Neutraled sprite pack (each image becomes a single-frame sprite).</summary>
    private static int ConvertSprites(string kristalDir, string modDir)
    {
        var srcDir = Path.Combine(kristalDir, "assets", "sprites");
        if (!Directory.Exists(srcDir)) return 0;
        var outDir = Path.Combine(modDir, "sprites");
        Directory.CreateDirectory(outDir);

        int count = 0;
        foreach (var png in Directory.GetFiles(srcDir, "*.png", SearchOption.AllDirectories))
        {
            var baseName = Path.GetFileNameWithoutExtension(png);
            var rel = Path.GetRelativePath(srcDir, png).Replace('\\', '/').Replace('/', '_');
            var frameFile = rel;   // keep the file name unique
            File.Copy(png, Path.Combine(outDir, frameFile), true);

            // Read the dimensions
            int w = 0, h = 0;
            try
            {
                using var img = new ImageMagick.MagickImage(png);
                w = (int)img.Width; h = (int)img.Height;
            }
            catch { }

            var def = new JsonObject
            {
                ["name"] = baseName,
                ["width"] = w,
                ["height"] = h,
                ["originX"] = w / 2,
                ["originY"] = h,
                ["marginLeft"] = 0, ["marginRight"] = 0, ["marginTop"] = 0, ["marginBottom"] = 0,
                ["bboxMode"] = 0,
                ["frames"] = new JsonArray
                {
                    new JsonObject { ["file"] = frameFile, ["targetX"] = 0, ["targetY"] = 0 }
                }
            };
            File.WriteAllText(Path.Combine(outDir, baseName + ".json"), def.ToJsonString(new JsonSerializerOptions(Paths.Json) { WriteIndented = true }));
            count++;
        }
        return count;
    }

    /// <summary>assets/sounds/**/* → Neutraled sound pack.</summary>
    private static int ConvertSounds(string kristalDir, string modDir)
    {
        var srcDir = Path.Combine(kristalDir, "assets", "sounds");
        if (!Directory.Exists(srcDir)) return 0;
        var outDir = Path.Combine(modDir, "sounds");
        Directory.CreateDirectory(outDir);

        int count = 0;
        foreach (var f in Directory.GetFiles(srcDir, "*.*", SearchOption.AllDirectories)
                     .Where(f => f.EndsWith(".ogg") || f.EndsWith(".wav") || f.EndsWith(".mp3")))
        {
            var baseName = Path.GetFileNameWithoutExtension(f);
            var ext = Path.GetExtension(f).ToLowerInvariant();
            var target = baseName + ext;
            File.Copy(f, Path.Combine(outDir, target), true);

            var def = new JsonObject
            {
                ["name"] = baseName,
                ["file"] = target,
                ["volume"] = 1.0,
                ["pitch"] = 1.0,
                ["type"] = ext.TrimStart('.'),
                ["preload"] = true
            };
            File.WriteAllText(Path.Combine(outDir, baseName + ".json"), def.ToJsonString(new JsonSerializerOptions(Paths.Json) { WriteIndented = true }));
            count++;
        }
        return count;
    }

    /// <summary>Copies the remaining files (lang / data / maps etc.) into files/ for manual use.</summary>
    /// <summary>Finds the Kristal engine directory: &lt;game root&gt;\Kristal-main (also accepts Kristal / kristal).</summary>
    private static string? FindKristalEngine(string gameRoot)
    {
        foreach (var n in new[] { "Kristal-main", "Kristal", "kristal" })
        {
            var p = Path.Combine(gameRoot, n);
            if (File.Exists(Path.Combine(p, "main.lua")) && Directory.Exists(Path.Combine(p, "mods")))
                return p;
        }
        return null;
    }

    /// <summary>Finds the LÖVE runtime: engine directory → Neutraled\tools\love → game root → PATH.</summary>
    private static string? FindLove(string gameRoot, string? engine)
    {
        var cands = new List<string>();
        if (engine != null)
        {
            cands.Add(Path.Combine(engine, "love.exe"));
            cands.Add(Path.Combine(engine, "lovec.exe"));
        }
        var ntl = Paths.NeutraledRoot(gameRoot);
        cands.Add(Path.Combine(ntl, "tools", "love", "love.exe"));
        cands.Add(Path.Combine(ntl, "tools", "love.exe"));
        cands.Add(Path.Combine(gameRoot, "love.exe"));
        foreach (var c in cands) if (File.Exists(c)) return c;

        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in path.Split(Path.PathSeparator))
        {
            try
            {
                if (dir.Trim().Length == 0) continue;
                var p = Path.Combine(dir.Trim(), "love.exe");
                if (File.Exists(p)) return p;
            }
            catch { }
        }
        return null;
    }

    /// <summary>Copies a whole directory (skipping .git so the repository is not stuffed into the mod).</summary>
    private static void CopyDir(string src, string dst)
    {
        Directory.CreateDirectory(dst);
        foreach (var f in Directory.GetFiles(src, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(src, f);
            if (rel.StartsWith(".git" + Path.DirectorySeparatorChar) || rel.StartsWith(".git/")) continue;
            var outPath = Path.Combine(dst, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
            File.Copy(f, outPath, true);
        }
    }

    private static int CopyMiscFiles(string kristalDir, string modDir)
    {
        var outDir = Path.Combine(modDir, "files");
        int count = 0;
        foreach (var sub in new[] { "lang", "data", "fonts" })
        {
            var src = Path.Combine(kristalDir, sub);
            if (!Directory.Exists(src)) continue;
            foreach (var f in Directory.GetFiles(src, "*", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(kristalDir, f);
                var dst = Path.Combine(outDir, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
                File.Copy(f, dst, true);
                count++;
            }
        }
        return count;
    }
}
