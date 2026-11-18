using static Neutraled.Builder.Lang;

namespace Neutraled.Builder;

/// <summary>B 面（b-side / weird route）存档：直接改写存档里的 B 面状态。
///
/// 游戏机制（反编译实证，见 dump/ch2 与 dump/ch5）：
///   · **B 面是否开启 = global.flag[915] > 0 且 global.flag[916] == 0**（scr_sideb_get_phase）。
///   · 进度全在 flag[915] 里：1 / 1.5 / 1.75 / 2 / 3 / 4 / 5 / 6 / 7 / 8 / 9 / 19 / 20（赋值点见 Phases 与
///     obj_weirdroute_manipulator 等；scr_sideb_active() = phase >= 3，即 flag[915] >= 7）。
///   · 第一次开启：obj_weirdroute_manipulator.gml:603  `if (flag[915] == 0 && flag[531] == 6) flag[915] = 1;`
///     —— flag[531] 是 city 入口那场遭遇的完成标记，所以从更早的位置转 B 面时要把它补成 6。
///   · **B 面不是只靠 915 就够了**：obj_weirdroute_manipulator.gml:706-712 每帧做
///     `if (915 > 0 && 916 == 0) { if (scr_sideb_checkencounters() >= 1) scr_sideb_fail(); }`，
///     而 scr_sideb_checkencounters() 遍历 19 个「A 面遭遇战已打」的标记，值 ≠ 0 且 ≠ 6 就计一次失败。
///     ⇒ 只要存档里有任何一场 A 面遭遇记录，改完 915 进游戏会被**立刻**判成 B 面失败（916 = 1），
///     表现就是「改了存档但游戏里毫无变化」。所以这 19 个标记必须一起清零（见 EncounterFlags）。
///   · ch3/ch4/ch5 **只读不写** flag[915]（三章唯一赋值是共用的 obj_room_town_hospital.gml:364 = 19），
///     所以「ch2 通了 B 面（915 = 20）」是后续章节 B 面对白/敌人/场景的前提。
///   · 通关 ch5 的 B 面结局才产生 `filech5_*_b` 文件名与 dr.ini 的 [side_b] complete / [G_x_y] SideB
///     （scr_complete_save_file_b：槽位 +3、filechoice_route = "_b"）。**那是通关产物，不是开关**，
///     写它不会让游戏认为你在玩 B 面。
///
/// 所以「以 B 面开启存档」= 拿一份该章的真实存档，把 flag[915] / flag[916] 改成目标阶段值
/// （ch2 的起点还要补 flag[531] = 6）。不复制模板、不改 currentroom、不碰 dr.ini ——
/// 存档内容与标记就不会再互相矛盾。
/// </summary>
public static class BSide
{
    /// <summary>一个 B 面阶段的展示信息：flag[915] 的值 / 该阶段通常所在房间（仅用于提示）/ 说明。</summary>
    public sealed record PhaseInfo(double FlagValue, string RoomName, string Title);

    /// <summary>ch2 的 B 面进度表（来自各对象的赋值点，顺序即剧情顺序）。</summary>
    public static readonly PhaseInfo[] Phases =
    [
        new(1,    "room_dw_city_intro",         "B 面起点：city 入口，Kris 带 Noelle 走向错路"),
        new(1.5,  "room_dw_city_big_1",         "city 街区：第一段遭遇全部完成"),
        new(2,    "room_dw_city_big_2",         "city 街区：第二段遭遇全部完成"),
        new(3,    "room_dw_city_big_2",         "Addison 剧情之后（拿到武器）"),
        new(4,    "room_dw_city_big_2",         "city 主街区（商店之后）"),
        new(5,    "room_dw_city_mice2",         "老鼠谜题（Noelle 施法），此时 plot = 77"),
        new(6,    "room_dw_city_berdly",        "Berdly 战胜利"),
        new(7,    "room_dw_city_mansion_front", "进入豪宅（entrance = 24）"),
        new(8,    "room_dw_mansion_entrance",   "豪宅大厅"),
        new(9,    "room_dw_mansion_east_4f_b",  "东塔 4F-B（Noelle 房间）"),
        new(19,   "room_hospital_rudy",         "医院 Rudy 病房"),
        new(20,   "room_hospital_hallway",      "医院走廊（ch2 B 面结局）"),
    ];

    /// <summary>scr_sideb_checkencounters() 检查的 19 个 A 面遭遇标记：值只能是 0 或 6。
    ///
    /// 任何一个既不是 0 也不是 6，游戏就认为「A 面打过了这场遭遇，B 面不成立」，
    /// 每帧调用一次 scr_sideb_fail() 把 flag[916] 置 1。实测（2026-11-18）：存档里 531=2/532=2/…/559=3，
    /// 改完 915=20 后进游戏 state 里 916 立刻变 1、phase 变 0、房间实例与 A 面完全一致。
    /// 清成 0 之后 B 面正常，豪宅入口重新出现 obj_forcefield ×2。</summary>
    public static readonly int[] EncounterFlags =
    [
        531, 532, 533, 534, 535, 538, 553, 554, 555, 556,
        559, 560, 561, 562, 563, 564, 565, 566, 567,
    ];

    /// <summary>托管存档目录（--link-saves 的 junction 目标）。**注意它不等于游戏实际读取的目录**，
    /// 没跑过 --link-saves 时它只是一份孤立副本（见 LiveSaveDir）。</summary>
    public static string SaveDir(string gameRoot) =>
        Path.Combine(Paths.NeutraledRoot(gameRoot), "saves", "DELTARUNE");

    /// <summary>游戏**真正读取**的存档目录。
    ///
    /// 设计上玩家存档由 --link-saves 搬进 Neutraled/saves/DELTARUNE，再用 junction 把
    /// %LOCALAPPDATA%\DELTARUNE 联过去；但链接**不是自动建的**。没建链接时
    /// SaveDir 里的 filech*/dr.ini 游戏一律看不见（实测：两处 filech2_9 的 mtime 各自独立
    /// ⇒ 是两份独立副本）。所以 B 面落槽位必须写到本函数返回的目录。</summary>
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
                        return managed;   // 已联接：两处是同一份数据
                }
            }
        }
        catch { }
        return local;   // 未联接：游戏读的是这里
    }

    /// <summary>true = 存档目录已通过 --link-saves 联接（写 SaveDir 就能被游戏看到）。</summary>
    public static bool IsSaveDirLinked(string gameRoot) =>
        string.Equals(LiveSaveDir(gameRoot), SaveDir(gameRoot), StringComparison.OrdinalIgnoreCase);

    /// <summary>落槽位前的一行说明：把「写到哪、为什么是这里」讲清楚，否则玩家会以为命令没生效。</summary>
    private static void LogSaveDirTarget(string gameRoot, string saveDir)
    {
        if (IsSaveDirLinked(gameRoot))
            Paths.Log(L("  存档目录: ") + saveDir + L("（已联接，游戏直接可读）"));
        else
            Paths.Log(L("  存档目录: ") + saveDir
                      + L("（游戏实际读取的位置；Neutraled/saves 未与它建立联接，想让存档受 --link-saves 管理可先跑一次该命令）"));
    }

    /// <summary>存档文件路径：filech&lt;chapter&gt;_&lt;slot&gt;（扩展名都没有，游戏就是这么写的）。</summary>
    public static string SavePath(string saveDir, int chapter, int slot) =>
        Path.Combine(saveDir, "filech" + chapter + "_" + slot);

    /// <summary>dr.ini 段名（= 游戏里的 scr_ini_chapter(ch, slot)）：ch&gt;=2 是 G_&lt;ch&gt;_&lt;slot&gt;，第 1 章是 G&lt;slot&gt;。</summary>
    public static string Section(int chapter, int slot) => chapter >= 2 ? $"G_{chapter}_{slot}" : $"G{slot}";

    /// <summary>复现 scr_sideb_get_phase()：0 = 未开启（或已失败），1/2/3/4 = 阶段 4 只有 ch5 收尾会到。</summary>
    public static int PhaseOf(double flag915, double flag916)
    {
        if (flag916 != 0) return 0;
        if (flag915 > 0 && flag915 < 4) return 1;
        if (flag915 >= 4 && flag915 < 7) return 2;
        if (flag915 >= 7 && flag915 < 20) return 3;
        if (flag915 >= 20) return 4;
        return 0;
    }

    /// <summary>阶段/进度的中文说明（列表与日志用）。</summary>
    public static string PhaseTitle(double flag915, double flag916)
    {
        if (flag916 != 0) return L("已失败/已结束（flag[916] = {0}）", flag916);
        if (flag915 <= 0) return L("未开启 B 面");
        var p = PhaseOf(flag915, 0);
        var known = Phases.FirstOrDefault(x => Math.Abs(x.FlagValue - flag915) < 0.001);
        var where = known != null ? known.Title : L("阶段之间");
        return L("phase {0}（{1}）", p, where);
    }

    /// <summary>把一段存档改写成 B 面状态。
    ///
    /// 只改三样东西：flag[915]（目标进度）、flag[916]（清 0，表示进行中）、ch2 的 flag[531]（= 6，
    /// 那场开启遭遇的完成标记）。currentroom / plot / 时间 / 队伍一律不动 —— 玩家继续从存档原来的位置玩，
    /// 但剧情已经按 B 面分支走。
    ///
    /// <paramref name="fromSlot"/> &gt;= 0 时从那个槽位复制一份再改（目标槽位可以不存在）；
    /// = -1 时就地改写目标槽位。
    /// 返回 0 成功 / 1 失败。</summary>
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

        // 默认值：ch2 = B 面起点（从存档当前位置接续走 B 面），其他章 = 20（ch2 B 面已通）。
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
            // 清掉 A 面遭遇标记：留着任何一条，游戏进关就会把 B 面判失败（scr_sideb_checkencounters）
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

            // 读回校验（写盘后的文件才作数）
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

    /// <summary>改写存档前先留一份原样备份：filech2_2 → filech2_2.bak-20261118-154501。
    /// 只保留最近 10 份，避免反复试验把存档目录塞满；备份失败不阻断改写（打印警告）。</summary>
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
    /// <summary>列出该章每个槽位的 B 面状态（只读）。顺带把 dr.ini 的 SideB 标出来作参考 ——
    /// 那个标记只在「通关 ch5 的 B 面结局」时被写入，**不代表现在是不是 B 面存档**。</summary>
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

    /// <summary>只读 dr.ini 的一个键（取不到返回 null）。</summary>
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
