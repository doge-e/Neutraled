using static Neutraled.Builder.Lang;

namespace Neutraled.Builder;

/// <summary>B-side (b-side / weird route) saves: rewrite the B-side state directly in the save file.
///
/// Game mechanics (verified by decompilation; see dump/ch2 and dump/ch5):
///   · **Whether the B-side is enabled = global.flag[915] > 0 and global.flag[916] == 0** (scr_sideb_get_phase).
///   · Progress lives entirely in flag[915]: 1 / 1.5 / 1.75 / 2 / 3 / 4 / 5 / 6 / 7 / 8 / 9 / 19 / 20 (assignment points in Phases and
///     obj_weirdroute_manipulator etc.; scr_sideb_active() = phase >= 3, i.e. flag[915] >= 7).
///   · First activation: obj_weirdroute_manipulator.gml:603  `if (flag[915] == 0 && flag[531] == 6) flag[915] = 1;`
///     -- flag[531] is the completion flag of the encounter at the city entrance, so switching to the B-side from an earlier point requires setting it to 6.
///   · **flag 915 alone is not enough for the B-side**: obj_weirdroute_manipulator.gml:706-712 runs every frame
///     `if (915 > 0 && 916 == 0) { if (scr_sideb_checkencounters() >= 1) scr_sideb_fail(); }`,
///     while scr_sideb_checkencounters() walks the 19 flags marking A-side encounters as fought; any value other than 0 or 6 counts as one failure.
///     ⇒ if the save records any A-side encounter at all, entering the game after editing 915 is **immediately** judged as a B-side failure (916 = 1),
///     which looks like "the save was edited but nothing changed in the game". So these 19 flags must be cleared together (see EncounterFlags).
///   · ch3/ch4/ch5 **only read, never write** flag[915] (the only assignment in those three chapters is the shared obj_room_town_hospital.gml:364 = 19),
///     so "ch2 cleared the B-side (915 = 20)" is the precondition for B-side dialogue/enemies/scenes in later chapters.
///   · Only clearing ch5's B-side ending produces the `filech5_*_b` file names and dr.ini's [side_b] complete / [G_x_y] SideB
///     (scr_complete_save_file_b: slot +3, filechoice_route = "_b"). **That is a completion artifact, not a switch**;
///     writing it does not make the game consider you to be playing the B-side.
///
/// So "a save opened in B-side mode" = take a real save of that chapter and change flag[915] / flag[916] to the target phase values
/// (for the ch2 start point, also set flag[531] = 6). No template copying, no currentroom change, no dr.ini edit --
/// then the save contents and the flags can no longer contradict each other.
/// </summary>
public static class BSide
{
    /// <summary>Display info for one B-side phase: the flag[915] value / the room the phase is usually in (for hints only) / description.</summary>
    public sealed record PhaseInfo(double FlagValue, string RoomName, string Title);

    /// <summary>ch2's B-side progress table (from the assignment points in each object; the order is the story order).</summary>
    public static readonly PhaseInfo[] Phases =
    [
        new(1,    "room_dw_city_intro",         "B-side start: city entrance, Kris leads Noelle down the wrong path"),
        new(1.5,  "room_dw_city_big_1",         "City block: first encounter section completed"),
        new(2,    "room_dw_city_big_2",         "City block: second encounter section completed"),
        new(3,    "room_dw_city_big_2",         "After the Addison scene (weapon acquired)"),
        new(4,    "room_dw_city_big_2",         "City main street (after the shop)"),
        new(5,    "room_dw_city_mice2",         "Mouse puzzle (Noelle casts), plot = 77 at this point"),
        new(6,    "room_dw_city_berdly",        "Berdly fight won"),
        new(7,    "room_dw_city_mansion_front", "Enter the mansion (entrance = 24)"),
        new(8,    "room_dw_mansion_entrance",   "Mansion hall"),
        new(9,    "room_dw_mansion_east_4f_b",  "East tower 4F-B (Noelle's room)"),
        new(19,   "room_hospital_rudy",         "Hospital: Rudy's room"),
        new(20,   "room_hospital_hallway",      "Hospital hallway (ch2 B-side ending)"),
    ];

    /// <summary>The 19 A-side encounter flags checked by scr_sideb_checkencounters(): the value may only be 0 or 6.
    ///
    /// If any of them is neither 0 nor 6, the game considers that "this encounter was fought on the A-side, so the B-side does not hold",
    /// and calls scr_sideb_fail() once per frame, setting flag[916] to 1. Measured (2026-11-18): the save had 531=2/532=2/.../559=3,
    /// and after changing 915=20, entering the game made 916 in state immediately 1, phase 0, and the room instances identical to the A-side.
    /// After clearing them to 0 the B-side works normally and the mansion entrance shows obj_forcefield ×2 again.</summary>
    public static readonly int[] EncounterFlags =
    [
        531, 532, 533, 534, 535, 538, 553, 554, 555, 556,
        559, 560, 561, 562, 563, 564, 565, 566, 567,
    ];

    /// <summary>Managed save directory (the junction target of --link-saves). **Note it is not the directory the game actually reads**;
    /// without --link-saves it is only an isolated copy (see LiveSaveDir).</summary>
    public static string SaveDir(string gameRoot) =>
        Path.Combine(Paths.NeutraledRoot(gameRoot), "saves", "DELTARUNE");

    /// <summary>The save directory the game **actually reads**.
    ///
    /// By design player saves are moved into Neutraled/saves/DELTARUNE by --link-saves, then a junction links
    /// %LOCALAPPDATA%\DELTARUNE to it; but that link is **not created automatically**. Without the link,
    /// the game sees no filech*/dr.ini in SaveDir at all (measured: the mtimes of the two filech2_9 copies are independent
    /// ⇒ they are two separate copies). So writing a B-side slot must go to the directory this function returns.</summary>
    public static string LiveSaveDir(string gameRoot)
    {
        var managed = SaveDir(gameRoot);
        var local = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DELTARUNE");
        try
        {
            if (Directory.Exists(local))
            {
                var linkTarget = new DirectoryInfo(local).LinkTarget;
                if (!string.IsNullOrEmpty(linkTarget))
                {
                    var resolved = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(local)!, linkTarget));
                    if (string.Equals(resolved.TrimEnd('\\'), Path.GetFullPath(managed).TrimEnd('\\'),
                            StringComparison.OrdinalIgnoreCase))
                        return managed;   // linked: both sides are the same data
                }
            }
        }
        catch { }
        return local;   // not linked: this is where the game reads from
    }

    /// <summary>true = the save directory is linked through --link-saves (writing SaveDir is visible to the game).</summary>
    public static bool IsSaveDirLinked(string gameRoot) =>
        string.Equals(LiveSaveDir(gameRoot), SaveDir(gameRoot), StringComparison.OrdinalIgnoreCase);

    /// <summary>One line before writing a slot: make clear "where it is written and why here", otherwise the player thinks the command did nothing.</summary>
    private static void LogSaveDirTarget(string gameRoot, string saveDir)
    {
        if (IsSaveDirLinked(gameRoot))
            Paths.Log(L("  存档目录: ") + saveDir + L("（已联接，游戏直接可读）"));
        else
            Paths.Log(L("  存档目录: ") + saveDir
                      + L("（游戏实际读取的位置；Neutraled/saves 未与它建立联接，想让存档受 --link-saves 管理可先跑一次该命令）"));
    }

    /// <summary>Save file path: filech&lt;chapter&gt;_&lt;slot&gt; (no extension at all; the game writes it that way).</summary>
    public static string SavePath(string saveDir, int chapter, int slot) =>
        Path.Combine(saveDir, "filech" + chapter + "_" + slot);

    /// <summary>dr.ini section name (= scr_ini_chapter(ch, slot) in the game): ch&gt;=2 is G_&lt;ch&gt;_&lt;slot&gt;, chapter 1 is G&lt;slot&gt;.</summary>
    public static string Section(int chapter, int slot) => chapter >= 2 ? $"G_{chapter}_{slot}" : $"G{slot}";

    /// <summary>Reproduces scr_sideb_get_phase(): 0 = not enabled (or already failed), 1/2/3/4 = phase 4, only reached at the ch5 finale.</summary>
    public static int PhaseOf(double flag915, double flag916)
    {
        if (flag916 != 0) return 0;
        if (flag915 > 0 && flag915 < 4) return 1;
        if (flag915 >= 4 && flag915 < 7) return 2;
        if (flag915 >= 7 && flag915 < 20) return 3;
        if (flag915 >= 20) return 4;
        return 0;
    }

    /// <summary>Description of the phase/progress for display (used by listings and logs).</summary>
    public static string PhaseTitle(double flag915, double flag916)
    {
        if (flag916 != 0) return L("已失败/已结束（flag[916] = {0}）", flag916);
        if (flag915 <= 0) return L("未开启 B 面");
        var p = PhaseOf(flag915, 0);
        var known = Phases.FirstOrDefault(x => Math.Abs(x.FlagValue - flag915) < 0.001);
        var where = known != null ? known.Title : L("阶段之间");
        return L("phase {0}（{1}）", p, where);
    }

    /// <summary>Rewrite a save into the B-side state.
    ///
    /// Only three things change: flag[915] (target progress), flag[916] (cleared to 0, meaning in progress), and ch2's flag[531] (= 6,
    /// the completion flag of that opening encounter). currentroom / plot / time / party are untouched -- the player keeps playing from the save's original position,
    /// but the story already follows the B-side branch.
    ///
    /// <paramref name="fromSlot"/> &gt;= 0 copies that slot and then modifies it (the target slot may not exist);
    /// = -1 rewrites the target slot in place.
    /// Returns 0 on success / 1 on failure.</summary>
    public static int MakeBSide(string gameRoot, int chapter, int slot, int fromSlot, double? flag915, bool allSlots)
    {
        if (chapter < 1 || chapter > 9)
        {
            Paths.Log(L("  [错误] 章节号不对: {0}", chapter));
            return 1;
        }

        var saveDir = LiveSaveDir(gameRoot);
        Directory.CreateDirectory(saveDir);
        LogSaveDirTarget(gameRoot, saveDir);

        // Default: ch2 = B-side start point (continue the B-side from the save's current position), other chapters = 20 (ch2 B-side cleared).
        var value = flag915 ?? (chapter == 2 ? 1.0 : 20.0);
        if (value < 0 || value > 100)
        {
            Paths.Log(L("  [错误] flag[915] 的值不合理: {0}", value));
            return 1;
        }

        var slots = allSlots ? new[] { 0, 1, 2 } : new[] { Math.Clamp(slot, 0, 5) };
        int changed = 0, missing = 0, skipped = 0;

        foreach (var s in slots)
        {
            var src = fromSlot >= 0 ? SavePath(saveDir, chapter, fromSlot) : SavePath(saveDir, chapter, s);
            var dst = SavePath(saveDir, chapter, s);

            if (!File.Exists(src))
            {
                missing++;
                Paths.Log(L("  槽 {0}: 没有可用的源存档（{1} 不存在），跳过", s, Path.GetFileName(src)));
                continue;
            }

            SaveFile sf;
            try { sf = SaveFile.Load(src); }
            catch (Exception ex)
            {
                skipped++;
                Paths.Log(L("  槽 {0}: 读存档失败：{1}", s, ex.Message));
                continue;
            }

            if (!sf.HasFlags)
            {
                skipped++;
                Paths.Log(L("  槽 {0}: 存档只有 {1} 行，放不下 flag 表（需要 {2} 行），跳过", s, sf.Lines.Count, SaveFile.FlagBase + SaveFile.FlagCount));
                continue;
            }
            if (!sf.LooksModern)
                Paths.Log(L("  槽 {0}: [警告] 存档有 {1} 行（ch2–ch5 通常是 {2} 行），仍按 flag 基址 {3} 处理",
                    s, sf.Lines.Count, SaveFile.ExpectedLines, SaveFile.FlagBase));

            BackupBeforeWrite(dst);

            var before = sf.GetFlag(915);
            sf.SetFlag(915, value);
            sf.SetFlag(916, 0);
            // Clear the A-side encounter flags: leaving any one of them makes the game judge the B-side as failed on entry (scr_sideb_checkencounters)
            var cleared = 0;
            foreach (var ef in EncounterFlags)
                if (sf.SetFlag(ef, 0)) cleared++;
            var touched531 = false;
            if (chapter == 2 && value >= 1) touched531 = sf.SetFlag(531, 6);

            try { sf.Save(dst); }
            catch (Exception ex)
            {
                skipped++;
                Paths.Log(L("  槽 {0}: 写存档失败：{1}", s, ex.Message));
                continue;
            }

            // Read back and verify (only the file as written counts)
            double check915 = 0, check916 = 1, check531 = 0;
            try
            {
                var back = SaveFile.Load(dst);
                check915 = back.GetFlag(915);
                check916 = back.GetFlag(916);
                check531 = back.GetFlag(531);
            }
            catch { }
            var bad531 = chapter == 2 && value >= 1 && Math.Abs(check531 - 6) > 0.001;
            if (Math.Abs(check915 - value) > 0.001 || check916 != 0 || bad531)
            {
                skipped++;
                Paths.Log(L("  槽 {0}: [错误] 写回校验失败（读回 915 = {1} / 916 = {2} / 531 = {3}）", s, check915, check916, check531));
                continue;
            }

            changed++;
            Paths.Log(L("  槽 {0}: flag[915] {1} → {2} / flag[916] = 0{3}{4} / {5}",
                s, before, value, touched531 ? L(" / flag[531] = 6") : "",
                cleared > 0 ? L(" / 清理 {0} 个 A 面遭遇标记", cleared) : "",
                PhaseTitle(value, 0)));
            Paths.Log(L("         角色 {0} · 房间 {1} · plot {2}（位置未改动，继续玩即按 B 面分支）",
                sf.PlayerName, sf.CurrentRoom, sf.Plot));
        }

        if (changed == 0)
        {
            Paths.Log(L("  [错误] 没有生成任何 B 面存档"));
            Paths.Log(L("         需要一个源存档：先正常进一次第 {0} 章（游戏会生成该槽位存档），", chapter));
            Paths.Log(L("         或者用 --from-slot <现成的槽位> 复制一份再改。"));
            return 1;
        }

        Paths.Log(L("  完成：{0} 个槽位已转成 B 面", changed)
                  + (missing > 0 ? L("，{0} 个缺少源存档", missing) : "")
                  + (skipped > 0 ? L("，{0} 个被跳过", skipped) : ""));
        if (chapter == 2 && value >= 1)
            Paths.Log(L("  说明：flag[531] 一起写成了 6（B 面开启那场遭遇的完成标记），否则游戏会把 B 面判成没开始。"));
        Paths.Log(L("  说明：同时清掉了 19 个 A 面遭遇标记（flag[531-535] 等），否则游戏一进关就会把 B 面判失败。"));
        if (chapter != 2 && value >= 20)
            Paths.Log(L("  说明：第 {0} 章自己不写 flag[915]，它只读这个值判断 B 面对白/敌人；20 = ch2 B 面已通。", chapter));
        return 0;
    }

    /// <summary>Keep an untouched backup before rewriting: filech2_2 → filech2_2.bak-20261118-154501.
    /// Only the 10 most recent are kept, so repeated experiments do not fill the save directory; a failed backup does not block the rewrite (a warning is printed).</summary>
    private static void BackupBeforeWrite(string path)
    {
        if (!File.Exists(path)) return;
        try
        {
            var bak = path + ".bak-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
            File.Copy(path, bak, overwrite: true);
            Paths.Log(L("  备份原存档：{0}", Path.GetFileName(bak)));
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
            {
                var files = new DirectoryInfo(dir).GetFiles(Path.GetFileName(path) + ".bak-*");
                Array.Sort(files, (a, b) => b.LastWriteTimeUtc.CompareTo(a.LastWriteTimeUtc));
                for (var i = 10; i < files.Length; i++)
                {
                    try { files[i].Delete(); } catch { }
                }
            }
        }
        catch (Exception ex)
        {
            Paths.Log(L("  [警告] 备份原存档失败（{0}），仍继续改写", ex.Message));
        }
    }
    /// <summary>List the B-side status of every slot in the chapter (read-only). dr.ini's SideB is shown for reference --
    /// that marker is only written when "the ch5 B-side ending is cleared" and **does not mean the save is a B-side save right now**.</summary>
    public static int ListSlots(string gameRoot, int chapter)
    {
        var saveDir = LiveSaveDir(gameRoot);
        LogSaveDirTarget(gameRoot, saveDir);
        var ini = Path.Combine(saveDir, "dr.ini");
        Paths.Log(L("第 {0} 章存档槽（0–2 进行中 / 3–5 已完成）：", chapter));

        int found = 0;
        for (int s = 0; s <= 5; s++)
        {
            var path = SavePath(saveDir, chapter, s);
            var sideB = ReadIniEntry(ini, Section(chapter, s), "SideB");
            if (!File.Exists(path))
            {
                Paths.Log(L("  槽 {0}: （空）{1}", s,
                    sideB != null ? L("  dr.ini SideB = {0}", sideB) : ""));
                continue;
            }

            found++;
            try
            {
                var sf = SaveFile.Load(path);
                var v915 = sf.GetFlag(915);
                var v916 = sf.GetFlag(916);
                Paths.Log(L("  槽 {0}: 角色 {1} · flag[915] = {2} · flag[916] = {3} · {4} · 房间 {5} · plot {6}",
                    s, sf.PlayerName, v915, v916, PhaseTitle(v915, v916), sf.CurrentRoom, sf.Plot));
                Paths.Log(L("         {0} 行{1}{2}", sf.Lines.Count,
                    sf.LooksModern ? "" : L("（不是 ch2–ch5 的标准 {0} 行）", SaveFile.ExpectedLines),
                    sideB != null ? L(" · dr.ini SideB = {0}（通关产物，不是开关）", sideB) : ""));
            }
            catch (Exception ex)
            {
                Paths.Log(L("  槽 {0}: 读失败：{1}", s, ex.Message));
            }
        }

        if (found == 0) Paths.Log(L("  这一章没有任何存档。先正常进一次游戏建一个，再用 --make-bside 转换。"));
        return 0;
    }

    /// <summary>Read one key of dr.ini (returns null when unavailable).</summary>
    private static string? ReadIniEntry(string iniPath, string section, string key)
    {
        try
        {
            if (!File.Exists(iniPath)) return null;
            bool inSection = false;
            foreach (var raw in File.ReadAllLines(iniPath))
            {
                var line = raw.Trim();
                if (line.StartsWith("[") && line.EndsWith("]"))
                {
                    inSection = line == "[" + section + "]";
                    continue;
                }
                if (!inSection || line.Length == 0 || line.StartsWith(";") || line.StartsWith("#")) continue;
                var eq = line.IndexOf('=');
                if (eq <= 0) continue;
                if (!line[..eq].Trim().Equals(key, StringComparison.OrdinalIgnoreCase)) continue;
                return line[(eq + 1)..].Trim().Trim('"');
            }
        }
        catch { }
        return null;
    }
}
