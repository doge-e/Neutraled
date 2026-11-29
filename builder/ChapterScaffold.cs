using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using static Neutraled.Builder.Lang;

namespace Neutraled.Builder;

/// <summary>--new-chapter: generates a **runnable** custom chapter from scratch (template + scaffold).
///
/// Read these before changing this file (all of them are pitfalls we already hit):
///   1. Mods.ScanMods accepts only three layouts; the most general is mods/&lt;mod&gt;/&lt;author&gt;/&lt;chapter*&gt;/,
///      and the leaf directory name **must start with "chapter" and be longer than 7** (Mods.IsChapterFolder); otherwise the whole mod is silently ignored.
///   2. mod.json must have "enabled": true; otherwise the scan (includeDisabled=false) skips it entirely.
///   3. A custom chapter must become a **timeline entry** in chapters.json: write the following in mod.json
///      {"timeline":true,"order":N,"name":"display name","slug":"ascii-slug"}.
///      It must bring its own base data.win (Chapters.cs:244 looks for &lt;mod&gt;/../data/&lt;display name&gt;/data.win, falling back to data/data.win),
///      otherwise DeployTimelines reports "parallel timeline is missing its own data". This command always writes data/data.win (independent of the display name).
///   4. The artifact directory name must contain "chapter" (api/ntl_is_root.gml:6 relies on it to decide "we are not in root"),
///      so the mod id is fixed to ntl.chapter.&lt;slug&gt; → the artifact directory ntl_timeline_N_ntl_chapter_* satisfies it naturally.
///   5. JSON meant for GML must always use UnsafeRelaxedJsonEscaping — GameMaker's json_parse cannot handle \uXXXX escapes.
///   6. Maps can only be read from program_directory + "Neutraled/kristal-maps/" (api/ntl_map_load.gml:13),
///      so go through the mod's files/ channel (Deploy copies the whole files/ tree under the leaf directory into the chapter directory, Program.cs:2030),
///      and also write a copy to the game root's Neutraled/kristal-maps/ as a double safeguard.
/// </summary>
public static class ChapterScaffold
{
    private const int Tile = 40;
    private const int RoomCols = 16;
    private const int RoomRows = 12;
    private const int RoomW = RoomCols * Tile;   // 640 — exactly one screen (room_width); drawing the whole image 1:1 needs no scrolling
    private const int RoomH = RoomRows * Tile;   // 480
    private const int ExitTop = 160;             // Top edge of the gap in the right wall
    private const int ExitBottom = 280;          // Bottom edge of the gap in the right wall
    private const int ExitX = 602;               // The player counts as "out of the room" once x reaches this value (player is 20 wide, clamp max is 620)

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    /// <summary>Generates a custom chapter. Returns 0 on success / 1 on failure.
    /// baseChapterArg uses the chapter string from Program.cs ("chapter1"…"chapter5").</summary>
    public static int Create(string gameRoot, string? rawName, string? rawAuthor, string mode, string baseChapterArg,
                             int slot, string? forkSpec, string template, bool force)
    {
        var ntlRoot = Paths.NeutraledRoot(gameRoot);
        var modsRoot = Paths.ModsRoot(gameRoot);

        // ---------- 1) Argument validation (on failure, say exactly what to change; do not just say "invalid argument")----------
        if (string.IsNullOrWhiteSpace(rawName))
        {
            Paths.Log(L("  [错误] --new-chapter 需要一个章节名字，例如："));
            Paths.Log(L("         ntl-gui.exe --new-chapter \"我的第一个章节\""));
            return 1;
        }
        var name = rawName.Trim();
        if (name.Equals("help", StringComparison.OrdinalIgnoreCase) || name == "?")
            return PrintScaffoldHelp(gameRoot);
        var bad = BadFileNameChar(name);
        if (bad != null) { Paths.Log(L("  [错误] 章节名字不能包含 {0}（它会当作 mod 目录名）", bad)); return 1; }
        var author = string.IsNullOrWhiteSpace(rawAuthor) ? "Player" : rawAuthor!.Trim();
        bad = BadFileNameChar(author);
        if (bad != null) { Paths.Log(L("  [错误] 作者名不能包含 {0}（它会当作目录名）", bad)); return 1; }

        mode = string.IsNullOrWhiteSpace(mode) ? "independent" : mode.Trim().ToLowerInvariant();
        if (mode != "independent" && mode != "overlay" && mode != "fork")
        {
            Paths.Log(L("  [错误] --mode 只支持 independent / overlay / fork（收到 '{0}'）", mode));
            return 1;
        }
        template = string.IsNullOrWhiteSpace(template) ? "room" : template.Trim().ToLowerInvariant();

        var baseNum = ChapterNumFrom(baseChapterArg);
        var baseName = "chapter" + baseNum;

        // ---------- 2) Fork source resolution ----------
        ModEntry? src = null;
        var leaf = baseName;
        if (mode == "fork")
        {
            if (string.IsNullOrWhiteSpace(forkSpec))
            {
                Paths.Log(L("  [错误] --mode fork 需要 --fork <mod目录名|mod id>[:作者[:chapterN]]"));
                Paths.Log(L("         先跑 ntl-gui.exe --new-chapter help 看可 fork 的清单，或见下面的列表"));
                ListForkable(modsRoot);
                return 1;
            }
            src = ResolveFork(modsRoot, forkSpec!.Trim());
            if (src == null) return 1;
            leaf = Path.GetFileName(src.Dir.TrimEnd('\\', '/'));
            Paths.Log(L("  [fork] 源章节：{0}（id={1}，chapter={2}）", Path.GetRelativePath(gameRoot, src.Dir), src.Id, src.Chapter));
        }

        // The leaf directory name must be recognized by Mods.IsChapterFolder; otherwise the mod is silently skipped
        if (!IsChapterFolderName(leaf))
        {
            Paths.Log(L("  [错误] mod 的叶子目录名必须是 \"root\" 或以 \"chapter\" 开头且长度 > 7，当前是 \"{0}\"", leaf));
            Paths.Log(L("         （Mods.IsChapterFolder 的硬性要求；fork 时说明源 mod 的目录结构不标准）"));
            return 1;
        }

        var slug = Slugify(name);
        var modId = "ntl.chapter." + slug;
        var prefix = "ch_" + slug.Replace('-', '_');
        var mapId = "ntl_" + slug + "_room";
        var theSlot = slot > 0 ? slot : SuggestSlot(modsRoot, Path.Combine(modsRoot, name));

        var modDir = Path.Combine(modsRoot, name, author);   // mods/<name>/<author>
        var leafDir = Path.Combine(modDir, leaf);            // mods/<name>/<author>/chapterN

        // ---------- 3) Template directory ----------
        var tplDir = Path.Combine(ntlRoot, "templates", "chapter-" + template);
        if (mode != "fork" && !Directory.Exists(tplDir))
        {
            Paths.Log(L("  [错误] 找不到模板目录：{0}", tplDir));
            Paths.Log(L("         可用模板："));
            var tplRoot = Path.Combine(ntlRoot, "templates");
            if (Directory.Exists(tplRoot))
                foreach (var d in Directory.GetDirectories(tplRoot))
                    Paths.Log("           - " + Path.GetFileName(d).Replace("chapter-", ""));
            else
                Paths.Log(L("           （Neutraled/templates 不存在 —— 安装包不完整？）"));
            return 1;
        }

        // ---------- 4) Create directories ----------
        if (Directory.Exists(leafDir))
        {
            if (!force)
            {
                Paths.Log(L("  [错误] 目录已存在：{0}", Path.GetRelativePath(gameRoot, leafDir)));
                Paths.Log(L("         换个章节名字，或者加 --force 覆盖（会先删掉这个目录再重建）"));
                return 1;
            }
            Paths.Log(L("  [覆盖] 先删除已存在的目录：{0}", Path.GetRelativePath(gameRoot, leafDir)));
            Directory.Delete(leafDir, true);
        }
        Directory.CreateDirectory(leafDir);
        Paths.Log(L("  [目录] {0}", Path.GetRelativePath(gameRoot, leafDir)));

        // ---------- 5) Write files ----------
        var wrote = new List<string>();
        if (mode == "fork")
        {
            CopyTree(src!.Dir, leafDir);
            // For a fork, the source mod's own base data lives in the mod-level directory (mods/<mod>/<author>/data/); move it over as well
            var srcModDir = ParentOf(ParentOf(src.Dir));
            var srcData = Path.Combine(srcModDir, "data");
            if (Directory.Exists(srcData))
            {
                CopyTree(srcData, Path.Combine(modDir, "data"));
                Paths.Log(L("  [fork] 复制源 mod 的 data/ 目录（基底 data.win 等）"));
            }
            RewriteForkModJson(gameRoot, Path.Combine(leafDir, "mod.json"), name, author, modId, theSlot, slug, src);
        }
        else
        {
            var vars = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["NAME"] = name,
                ["AUTHOR"] = author,
                ["SLOT"] = theSlot.ToString(),
                ["BASE_CHAPTER"] = baseNum.ToString(),
                ["CHAPTER_FOLDER"] = leaf,
                ["MOD_ID"] = modId,
                ["PREFIX"] = prefix,
                ["MAP_ID"] = mapId,
                ["DIR_NAME"] = name,
                ["MODE"] = mode,
                ["MODE_LABEL"] = mode == "overlay" ? "official chapter overlay" : "standalone chapter",
                ["TEMPLATE"] = "chapter-" + template,
                ["DATE"] = DateTime.Now.ToString("yyyy-MM-dd"),
                ["EXIT_X"] = ExitX.ToString(),
                ["CHAPTER_DECL"] = ChapterDeclText(mode, baseNum, theSlot, name, slug),
                ["BOOT"] = BuildBoot(mode, name, mapId, prefix),
                ["GUARD"] = BuildGuard(mode, name, leaf)
            };
            foreach (var f in Directory.GetFiles(tplDir, "*.tmpl", SearchOption.AllDirectories).OrderBy(x => x))
            {
                var rel = Path.GetRelativePath(tplDir, f);
                // Placeholders can appear in file names too: template gml/{{PREFIX}}_frame.gml.tmpl -> gml/ch_xxx_frame.gml
                // (script name = file name; ntl_hook("on_frame", <PREFIX>_frame) in GML must match it;
                //   a generic file name like frame.gml collides with a built-in game script, and once the Injector renames it the hook breaks)
                var outRel = rel.Substring(0, rel.Length - ".tmpl".Length);
                foreach (var kv in vars) outRel = outRel.Replace("{{" + kv.Key + "}}", kv.Value);
                var dst = Path.Combine(leafDir, outRel);
                var text = File.ReadAllText(f);
                foreach (var kv in vars) text = text.Replace("{{" + kv.Key + "}}", kv.Value);
                var left = Regex.Match(text, @"\{\{[A-Z_]+\}\}");
                if (left.Success)
                    Paths.Log(L("  [警告] 模板 {0} 里还有没替换的占位符 {1}（模板比脚手架新？）", rel, left.Value));
                Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
                File.WriteAllText(dst, text, new UTF8Encoding(false));   // No BOM: consistent with other mods' gml
                wrote.Add(dst);
                Paths.Log(L("  [写] {0}", Path.GetRelativePath(gameRoot, dst)));
            }
        }

        // ---------- 6) Base data.win for timeline chapters (not needed in overlay mode) ----------
        if (mode != "overlay")
        {
            var dataDir = Path.Combine(modDir, "data");
            var dataWin = Path.Combine(dataDir, "data.win");
            if (File.Exists(dataWin))
            {
                Paths.Log(L("  [跳过] 已有基底数据：{0}（想换就手动删掉它再跑一次）", Path.GetRelativePath(gameRoot, dataWin)));
            }
            else
            {
                Directory.CreateDirectory(dataDir);
                // When the fork has its own data/<old name>/data.win, flatten it to data/data.win first
                var own = Directory.GetFiles(dataDir, "data.win", SearchOption.AllDirectories).FirstOrDefault();
                var origin = "";
                if (own != null) { File.Copy(own, dataWin, true); origin = "bundled with the fork"; }
                else
                {
                    var srcWin = Paths.BackupDataWin(gameRoot, baseName);
                    origin = "official vanilla backup";
                    if (!File.Exists(srcWin))
                    {
                        srcWin = Paths.ChapterDataWin(gameRoot, baseName);
                        origin = "current chapter (may already contain other mods' content)";
                        if (File.Exists(srcWin))
                            Paths.Log(L("  [警告] 没找到 {0} 的官方原版备份，退而用当前 data.win", baseName));
                    }
                    if (!File.Exists(srcWin))
                    {
                        Paths.Log(L("  [错误] 找不到 {0} 的 data.win（备份目录和游戏目录都没有）", baseName));
                        Paths.Log(L("         先跑一次：ntl-gui.exe --deploy --chapter {0}   （它会自动备份原版）", baseName));
                        return 1;
                    }
                    File.Copy(srcWin, dataWin, false);
                }
                Paths.Log(L("  [写] {0}（{1}，{2:F1} MB）", Path.GetRelativePath(gameRoot, dataWin), origin, new FileInfo(dataWin).Length / 1048576.0));
                wrote.Add(dataWin);
            }
        }

        // ---------- 7) Room map (PNG + map.json) ----------
        // A fork is a "full copy": the source chapter's own maps/resources already come along inside its files/,
        // so stuffing in an unused room image would only make people think the forked chapter uses that image.
        if (template == "room" && mode != "overlay" && mode != "fork")
        {
            var mapDirs = new List<string> { Path.Combine(leafDir, "files", "Neutraled", "kristal-maps") };
            mapDirs.Add(Path.Combine(ntlRoot, "kristal-maps"));
            foreach (var dir in mapDirs)
            {
                Directory.CreateDirectory(dir);
                var cv = new PngWrite.Canvas(RoomW, RoomH);
                DrawRoom(cv);
                var png = Path.Combine(dir, mapId + ".png");
                PngWrite.Save(png, RoomW, RoomH, cv.Px);
                var js = Path.Combine(dir, mapId + ".map.json");
                File.WriteAllText(js, MapJson(mapId, name), new UTF8Encoding(false));
                Paths.Log(L("  [写] {0}（{1}x{2}）", Path.GetRelativePath(gameRoot, png), RoomW, RoomH));
                wrote.Add(png); wrote.Add(js);
            }
        }

        // ---------- 8) Next steps ----------
        Paths.Log("");
        Paths.Log(L("===== 章节已生成 ====="));
        Paths.Log(L("  章节名   : {0}   （章节选择器里显示的就是它）", name));
        Paths.Log(L("  顺序号   : {0}     （章节选择器里的位置；改 mod.json 的 order 就能改）", theSlot));
        Paths.Log(L("  mod 目录 : {0}", Path.GetRelativePath(gameRoot, leafDir)));
        if (mode == "fork") Paths.Log(L("  fork 自  : {0}", Path.GetRelativePath(gameRoot, src!.Dir)));
        if (mode != "overlay") Paths.Log(L("  基底数据 : {0} ← 官方 {1}", Path.GetRelativePath(gameRoot, Path.Combine(modDir, "data", "data.win")), baseName));
        if (template == "room" && mode != "overlay" && mode != "fork") Paths.Log(L("  房间地图 : Neutraled/kristal-maps/{0}.png + .map.json", mapId));
        Paths.Log(L("  日志     : %LOCALAPPDATA%\\DRTL<顺序号>_<短码>\\Neutraled\\dr-api.log   ← 章节进程（= 本 mod 的存档目录）"));
        Paths.Log(L("             %LOCALAPPDATA%\\DELTARUNE\\Neutraled\\dr-api.log   ← 章节选择器/根阶段"));
        Paths.Log("");
        Paths.Log(L("下一步（一条一条复制执行）："));
        if (mode == "overlay")
        {
            Paths.Log(L("  1) ntl-gui.exe --deploy --chapter {0} --force     把 mod 叠加进官方第 {1} 章", baseName, baseNum));
            Paths.Log(L("  2) 启动 DELTARUNE（Steam），进第 {0} 章看效果", baseNum));
        }
        else
        {
            Paths.Log(L("  1) ntl-gui.exe --deploy --chapter root --force           生成章节产物（平行时间线会自动一起生成）"));
            Paths.Log(L("  2) 启动 DELTARUNE（Steam）→ 章节选择器里翻到你的章节"));
        }
        Paths.Log(L("  教程：Neutraled/docs/CHAPTER_DEV.md"));
        return 0;
    }

    /// <summary>--new-chapter help: lists the available templates and the existing chapters that can be forked (no need to read the source).</summary>
    private static int PrintScaffoldHelp(string gameRoot)
    {
        var ntlRoot = Paths.NeutraledRoot(gameRoot);
        Paths.Log(L("用法：ntl-gui.exe --new-chapter <章节名字> [选项]"));
        Paths.Log(L("      ntl-gui.exe --new-chapter help            看这份帮助"));
        Paths.Log("");
        Paths.Log(L("选项：--author <作者>  --mode independent|overlay|fork  --chapter chapterN"));
        Paths.Log(L("      --slot N  --fork <mod>[:作者[:chapterN]]  --template room|empty  --force"));
        Paths.Log("");
        Paths.Log(L("可用模板（") + Path.Combine(ntlRoot, "templates") + L("）："));
        var tplRoot = Path.Combine(ntlRoot, "templates");
        if (Directory.Exists(tplRoot))
            foreach (var d in Directory.GetDirectories(tplRoot))
                Paths.Log("   - " + Path.GetFileName(d).Replace("chapter-", ""));
        else
            Paths.Log(L("   （Neutraled/templates 不存在 —— 安装包不完整？）"));
        Paths.Log("");
        Paths.Log(L("可 fork 的现成章节（--fork 后面写 <mod目录名>[:作者[:chapterN]]）："));
        ListForkable(Paths.ModsRoot(gameRoot));
        return 0;
    }

    // ================= Argument handling =================

    private static string? BadFileNameChar(string s)
    {
        foreach (var c in s)
            if (c < 32 || c == '\\' || c == '/' || c == ':' || c == '*' || c == '?' || c == '"' || c == '<' || c == '>' || c == '|')
                return "'" + c + "'";
        if (s == "." || s == "..") return "\".\" or \"..\"";
        return null;
    }

    /// <summary>"chapter3" → 3; without a number assume 1 (the base can only come from official chapters 1..7).</summary>
    private static int ChapterNumFrom(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return 1;
        var m = Regex.Match(s, "([0-9]+)");
        if (!m.Success) return 1;
        return Math.Clamp(int.Parse(m.Groups[1].Value), 1, 7);
    }

    private static bool IsChapterFolderName(string leaf) =>
        leaf.Equals("root", StringComparison.OrdinalIgnoreCase) ||
        (leaf.StartsWith("chapter", StringComparison.OrdinalIgnoreCase) && leaf.Length > 7);

    /// <summary>Squeezes any name into a short ASCII name (keeping only a-z0-9 and -), used for the mod id / script prefix / map file name / artifact directory name.
    /// A purely Chinese name squeezes to empty → fall back to a stable hash of the name (it **must be deterministic**: the artifact directory name goes into the save directory name, so changing it makes player saves "disappear").</summary>
    private static string Slugify(string name)
    {
        var sb = new StringBuilder();
        foreach (var c in name.ToLowerInvariant())
        {
            if ((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9')) sb.Append(c);
            else if (c == '-' || c == '_' || c == ' ') { if (sb.Length > 0 && sb[sb.Length - 1] != '-') sb.Append('-'); }
        }
        var s = sb.ToString().Trim('-');
        if (s.Length > 24) s = s.Substring(0, 24).Trim('-');
        if (s.Length == 0)
        {
            uint h = 2166136261u;
            foreach (var c in Encoding.UTF8.GetBytes(name)) { h ^= c; h *= 16777619u; }
            s = "c" + h.ToString("x8");
        }
        return s;
    }

    private static string JsonStr(string s) => JsonSerializer.Serialize(s, JsonOpts);

    /// <summary>Text of an element of the chapters array in mod.json.
    /// Independent chapters use the **object form**: they supply both a Chinese display name (name) and an ASCII path name (slug, which determines the artifact directory);
    /// an overlay uses the string form Chapter:N (no ~, no name → only overlays official chapter N and produces no chapter entry).</summary>
    private static string ChapterDeclText(string mode, int baseNum, int slot, string name, string slug) =>
        mode == "overlay"
            ? JsonStr("Chapter:" + baseNum)
            : "{\"timeline\": true, \"order\": " + slot + ", \"name\": " + JsonStr(name) + ", \"slug\": " + JsonStr(slug) + "}";

    /// <summary>The "anti-wrong-injection" guard at the very top of main.gml.
    ///
    /// Why it is needed: an independent chapter mod's leaf directory name must be chapterN (otherwise the
    /// "base chapter usable" check at Program.cs:2223 skips the whole chapter), and Mods.ScanMods also uses that
    /// directory name to decide "which chapter this mod belongs to" → so with --deploy --chapter chapterN / --deploy-all,
    /// this mod's entry script gets injected into **official chapter N**. Official chapter 4 should not become our test room.
    /// So the first thing the entry script does is confirm it runs in **this mod's own artifact directory** (the directory name contains ntl_timeline_).</summary>
    private static string BuildGuard(string mode, string name, string leaf)
    {
        if (mode == "overlay")
            return "// Overlay mode: this mod is meant to take effect inside an official chapter, so no guard is needed.";

        return "// ⚠ Anti-wrong-injection guard (every standalone chapter needs this): this mod's directory name is " + leaf + ", and Neutraled also treats it\n"
             + "//   as \"the mod that belongs to " + leaf + "\", so with --deploy --chapter " + leaf + " / --deploy-all\n"
             + "//   this entry script gets injected into **official chapters**. Confirm here that the working directory really is this mod's own chapter artifact\n"
             + "//   (artifact directory names are generated by Neutraled and always contain ntl_timeline_); if not, exit immediately without taking over the screen.\n"
             + "if (string_pos(\"ntl_timeline_\", string_lower(string(working_directory))) <= 0)\n"
             + "{\n"
             + "    ntl_log(\"chapter\", \"[" + name + "] not inside this mod's chapter artifact, skipping init: \" + string(working_directory));\n"
             + "    exit;\n"
             + "}";
    }

    /// <summary>The {{BOOT}} section of main.gml. Placeholders are all substituted here (to avoid depending on dictionary replacement order).</summary>
    private static string BuildBoot(string mode, string name, string mapId, string prefix)
    {
        if (mode == "overlay")
            return "// Overlay mode: do not take over the screen (no ntl_player_test call); this mod only layers onto an official chapter\n"
                 + "ntl_log(\"chapter\", \"[" + name + "] overlay mode: layered onto the official chapter; edit the story / add objects here\");";

        return "// Load the room map bundled with this mod and place a controllable player (Neutraled takes over the screen and per-frame movement/interaction automatically)\n"
             + "var _ok = ntl_player_test(\"" + mapId + "\");\n"
             + "if (_ok == 1) ntl_log(\"chapter\", \"[" + name + "] room loaded: " + mapId + " (arrow keys/WASD to move, E/Z to interact)\");\n"
             + "else ntl_log(\"chapter\", \"[" + name + "] [Warning] room load failed: " + mapId + " — check that Neutraled/kristal-maps/" + mapId + ".png and .map.json are deployed\");";
    }

    /// <summary>Current maximum chapter order + 1 (at least 6) — new chapters go last by default, so the user does not have to think about a slot.
    /// excludeDir: the mod directory being generated this time (when regenerating, its own old declaration must be ignored, otherwise order increments on every run).</summary>
    private static int SuggestSlot(string modsRoot, string? excludeDir = null)
    {
        var max = 5;
        var skip = string.IsNullOrEmpty(excludeDir) ? null : excludeDir!.TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        try
        {
            foreach (var mj in Directory.GetFiles(modsRoot, "mod.json", SearchOption.AllDirectories))
            {
                if (skip != null && mj.StartsWith(skip, StringComparison.OrdinalIgnoreCase)) continue;
                JsonNode? node;
                try { node = JsonNode.Parse(File.ReadAllText(mj)); } catch { continue; }
                if (node?["chapters"] is not JsonArray arr) continue;
                foreach (var it in arr)
                {
                    if (it is JsonValue v && v.TryGetValue<string>(out var s))
                    {
                        var m = Regex.Match(s, "^~?Chapter:([0-9]+)");
                        if (m.Success) max = Math.Max(max, int.Parse(m.Groups[1].Value));
                    }
                    else if (it is JsonObject o && int.TryParse(o["order"]?.ToString(), out var ord))
                        max = Math.Max(max, ord);
                }
            }
        }
        catch { }
        return max + 1;
    }

    // ================= fork =================

    private static string ParentOf(string path) => Path.GetDirectoryName(path.TrimEnd('\\', '/')) ?? "";

    private static List<ModEntry> AllModsForFork(string modsRoot) =>
        Mods.ScanMods(modsRoot, "root", includeDisabled: true, allChapters: true);

    private static void ListForkable(string modsRoot)
    {
        List<ModEntry> all;
        try { all = AllModsForFork(modsRoot); }
        catch (Exception ex) { Paths.Log(L("  [错误] 扫描 mods 失败：") + ex.Message); return; }
        Paths.Log(L("         可 fork 的 mod 章节目录："));
        var n = 0;
        foreach (var m in all.OrderBy(x => ParentOf(x.Dir), StringComparer.OrdinalIgnoreCase)
                             .ThenBy(x => x.Dir, StringComparer.OrdinalIgnoreCase))
        {
            if (n++ >= 40) { Paths.Log(L("           ……（还有更多，已省略）")); break; }
            var modName = Path.GetFileName(ParentOf(ParentOf(m.Dir)));
            Paths.Log("           - " + modName + ":" + (m.Author ?? "") + ":" + Path.GetFileName(m.Dir)
                    + "   (id=" + m.Id + (string.IsNullOrEmpty(m.Chapter) ? "" : ", chapter=" + m.Chapter) + ")");
        }
    }

    /// <summary>--fork spec: &lt;mod directory name|mod id|name&gt;[:author[:chapterN]]; any segment may be omitted.</summary>
    private static ModEntry? ResolveFork(string modsRoot, string spec)
    {
        var parts = spec.Split(':');
        var wantMod = parts[0].Trim();
        var wantAuthor = parts.Length > 1 ? parts[1].Trim() : "";
        var wantLeaf = parts.Length > 2 ? parts[2].Trim() : "";
        List<ModEntry> all;
        try { all = AllModsForFork(modsRoot); }
        catch (Exception ex) { Paths.Log(L("  [错误] 扫描 mods 失败：") + ex.Message); return null; }

        var cands = all.Where(m =>
                (string.Equals(m.Id, wantMod, StringComparison.OrdinalIgnoreCase)
                 || string.Equals(Path.GetFileName(ParentOf(ParentOf(m.Dir))), wantMod, StringComparison.OrdinalIgnoreCase)
                 || string.Equals(m.Name, wantMod, StringComparison.OrdinalIgnoreCase))
                && (wantAuthor.Length == 0 || string.Equals(m.Author, wantAuthor, StringComparison.OrdinalIgnoreCase))
                && (wantLeaf.Length == 0 || string.Equals(Path.GetFileName(m.Dir), wantLeaf, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(m => m.Dir, StringComparer.OrdinalIgnoreCase).ToList();

        if (cands.Count == 0)
        {
            Paths.Log(L("  [错误] 找不到要 fork 的 mod：「{0}」", spec));
            Paths.Log(L("         用法：--fork <mod目录名|mod id>[:作者[:chapterN]]"));
            ListForkable(modsRoot);
            return null;
        }
        if (cands.Count > 1)
        {
            Paths.Log(L("  [提示] 「{0}」匹配到 {1} 个，取第一个：{2}", spec, cands.Count, cands[0].Dir));
            foreach (var c in cands.Skip(1)) Paths.Log(L("         其它候选：") + c.Dir);
        }
        return cands[0];
    }

    private static void CopyTree(string src, string dst)
    {
        Directory.CreateDirectory(dst);
        foreach (var f in Directory.GetFiles(src, "*", SearchOption.AllDirectories))
        {
            var to = Path.Combine(dst, Path.GetRelativePath(src, f));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(f, to, true);
        }
    }

    /// <summary>After forking, rewrites mod.json into a "new chapter": changes id/name/author, forces enabled, and replaces chapters with the new timeline entry.</summary>
    private static void RewriteForkModJson(string gameRoot, string mjPath, string name, string author, string modId,
                                           int slot, string slug, ModEntry src)
    {
        JsonObject obj;
        if (File.Exists(mjPath))
        {
            try { obj = JsonNode.Parse(File.ReadAllText(mjPath)) as JsonObject ?? new JsonObject(); }
            catch (Exception ex) { Paths.Log(L("  [警告] 源 mod.json 解析失败（") + ex.Message + L("），按空对象重建")); obj = new JsonObject(); }
        }
        else obj = new JsonObject();

        Paths.Log(L("  [fork] 原 chapters 声明 ") + (obj["chapters"]?.ToJsonString() ?? L("(无)"))
                + L(" → 替换成新的时间线条目（order ") + slot + L("）"));
        if (obj["kristal_external"] != null)
            Paths.Log(L("  [警告] 源 mod 是外部引擎章节（kristal_external），fork 后成了普通时间线章节；要保留外部启动请手动改回"));

        obj["id"] = modId;
        obj["name"] = name;
        obj["author"] = author;
        obj["enabled"] = true;
        obj["version"] = (obj["version"]?.ToString() ?? "1.0.0").Trim('"');
        obj["description"] = "Forked from " + (src.Name ?? "?") + " (ntl-gui.exe --new-chapter --mode fork)";
        obj["chapters"] = new JsonArray(new JsonObject
        {
            ["timeline"] = true,
            ["order"] = slot,
            ["name"] = name,
            ["slug"] = slug
        });
        File.WriteAllText(mjPath, obj.ToJsonString(JsonOpts) + "\n", new UTF8Encoding(false));
        Paths.Log(L("  [写] ") + Path.GetRelativePath(gameRoot, mjPath));
    }

    // ================= Room background =================

    /// <summary>Draws a 640x480 room background (the geometry must match the collision / object coordinates in MapJson).</summary>
    private static void DrawRoom(PngWrite.Canvas cv)
    {
        for (var ty = 0; ty < RoomRows; ty++)
            for (var tx = 0; tx < RoomCols; tx++)
            {
                var light = ((tx + ty) & 1) == 0;
                cv.Fill(tx * Tile, ty * Tile, Tile, Tile, light ? 52 : 44, light ? 52 : 44, light ? 64 : 54);
            }

        void Wall(int x, int y, int w, int h)
        {
            cv.Fill(x, y, w, h, 104, 108, 128);
            cv.Fill(x, y, w, 3, 150, 156, 182);
            cv.Frame(x, y, w, h, 58, 60, 74, 2);
        }

        Wall(0, 0, RoomW, Tile);
        Wall(0, RoomH - Tile, RoomW, Tile);
        Wall(0, 0, Tile, RoomH);
        Wall(600, 0, 40, ExitTop);
        Wall(600, ExitBottom, 40, RoomH - ExitBottom);

        // Exit: golden threshold + right arrow (this segment is empty in collision, so you really can walk out)
        cv.Fill(600, ExitTop, 40, ExitBottom - ExitTop, 92, 74, 24);
        cv.Frame(600, ExitTop, 40, ExitBottom - ExitTop, 236, 196, 72, 3);
        ArrowRight(cv, 606, 220, 11);
        ArrowRight(cv, 622, 220, 11);

        // Signpost (corresponds to the map object Sign — approaching it in game shows [E] Sign)
        cv.Fill(300, 180, 40, 40, 226, 220, 196);
        cv.Frame(300, 180, 40, 40, 120, 100, 60, 3);
        cv.Fill(316, 190, 8, 14, 96, 76, 44);
        cv.Fill(316, 210, 8, 6, 96, 76, 44);

        // Spawn point marker (corresponds to Spawn in markers)
        cv.Frame(100, 100, 20, 20, 120, 220, 140, 2);
        cv.Fill(108, 108, 4, 4, 120, 220, 140);

        // Direction arrow on the ground
        cv.Fill(276, 236, 44, 8, 132, 136, 160);
        ArrowRight(cv, 324, 240, 10);
    }

    private static void ArrowRight(PngWrite.Canvas cv, int x, int y, int size)
    {
        for (var i = 0; i < size; i++)
            cv.Fill(x + i, y - (size - i), 1, 2 * (size - i), 200, 204, 226);
    }

    private static JsonObject Coll(int x, int y, int w, int h) => new()
    {
        ["x"] = x, ["y"] = y, ["w"] = w, ["h"] = h
    };

    /// <summary>Map JSON. Key names must match api/ntl_map_load.gml exactly
    /// (none of width/height/tileWidth/tileHeight/collision/objectGroups/properties may be omitted,
    ///  otherwise variable_struct_get errors out right after json_parse).</summary>
    private static string MapJson(string mapId, string name)
    {
        JsonObject Obj(int x, int y, int w, int h, string nm, string type) => new()
        {
            ["name"] = nm,
            ["type"] = type,
            ["x"] = x, ["y"] = y, ["w"] = w, ["h"] = h,
            ["point"] = false,
            ["props"] = new JsonObject()
        };

        var root = new JsonObject
        {
            ["width"] = RoomW,
            ["height"] = RoomH,
            ["tileWidth"] = Tile,
            ["tileHeight"] = Tile,
            ["image"] = mapId,
            ["imageW"] = RoomW,
            ["imageH"] = RoomH,
            ["properties"] = new JsonObject
            {
                ["displayname"] = name,
                ["generator"] = "ntl-gui.exe --new-chapter"
            },
            ["objectGroups"] = new JsonArray(
                new JsonObject
                {
                    ["name"] = "objects",
                    ["objects"] = new JsonArray(
                        Obj(300, 180, 40, 40, "Sign", "sign"),
                        Obj(600, ExitTop, 40, ExitBottom - ExitTop, "Exit", "exit"))
                },
                new JsonObject
                {
                    ["name"] = "markers",
                    ["objects"] = new JsonArray(Obj(100, 100, 20, 20, "Spawn", "spawn"))
                },
                new JsonObject { ["name"] = "collision", ["objects"] = new JsonArray() }),
            ["collision"] = new JsonArray(
                Coll(0, 0, RoomW, Tile),
                Coll(0, RoomH - Tile, RoomW, Tile),
                Coll(0, 0, Tile, RoomH),
                Coll(600, 0, 40, ExitTop),
                Coll(600, ExitBottom, 40, RoomH - ExitBottom))
        };
        return root.ToJsonString(JsonOpts) + "\n";
    }
}
