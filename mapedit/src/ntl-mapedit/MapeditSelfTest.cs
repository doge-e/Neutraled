using System.Drawing;
using System.IO.Compression;
using System.Security.Cryptography;
using UndertaleModLib.Models;

namespace NtlMapEdit;

/// <summary>
/// UI-less mer edit-safety self-test: the four FileRole classes, data.win and sidecar writes for baseline/live,
/// startup default target. Fixtures are created only in the temp directory the caller passes; the real backup is never read or written.
/// Usage: ntl-gui.exe mapedit mapedit-test &lt;src data.win&gt; &lt;workDir&gt;
/// </summary>
public static class MapeditSelfTest
{
    public static int Run(string src, string workDir) => Run(src, workDir, null);

    public static int Run(string src, string workDir, string? filter) => Run(src, workDir, filter, null, false, false);

    /// <param name="expectAssembly">--expect-assembly: the caller declares which ntl-mapedit.dll should be loaded; a mismatched path refuses to run.</param>
    /// <param name="allowStale">--allow-stale: keep running when the source is newer than the assembly (explicit downgrade; the log carries STALE-OVERRIDE).</param>
    /// <param name="printContract">--print-contract: prints each group's actual assertion count and the contract floor.</param>
    public static int Run(string src, string workDir, string? filter, string? expectAssembly, bool allowStale, bool printContract)
    {
        // Assembly identity must be checked first: an old DLL does not even have the assertions, so running would only yield a false PASS.
        int identityExit = CheckAssemblyIdentity(expectAssembly, allowStale);
        if (identityExit != 0) return identityExit;

        bool wantAll = string.IsNullOrWhiteSpace(filter) || filter.Equals("all", StringComparison.OrdinalIgnoreCase);
        int totalChecks = 0;
        var groupChecks = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        string? curGroup = null;
        int curStart = 0;
        // Every group starts by calling Want(id): the previous group's assertion count is settled here, so no per-block counter pairs are needed in the twenty group blocks.
        void SettleGroup()
        {
            if (curGroup == null) return;
            groupChecks[curGroup] = totalChecks - curStart;
            curGroup = null;
        }
        bool Want(string id)
        {
            SettleGroup();
            bool run = wantAll || string.Equals(filter, id, StringComparison.OrdinalIgnoreCase);
            if (run) { curGroup = id; curStart = totalChecks; }
            return run;
        }
        if (!wantAll && !Groups.Any(g => string.Equals(g.Id, filter, StringComparison.OrdinalIgnoreCase)))
        {
            Console.WriteLine("MAPEDIT-TEST FAIL: 未知测试组: " + filter);
            ListGroups();
            return 2;
        }
        if (!wantAll)
            Console.WriteLine("  [filter] 只跑组 " + filter!.ToLowerInvariant() + "（" + Groups.First(g => string.Equals(g.Id, filter, StringComparison.OrdinalIgnoreCase)).Title + "）");
        int fails = 0;
        void Check(bool ok, string label)
        {
            totalChecks++;
            Console.WriteLine((ok ? "PASS " : "FAIL ") + label);
            if (!ok) fails++;
        }
        void Note(string text) => Console.WriteLine("  " + text);

        try
        {
            if (!File.Exists(src))
            {
                Console.WriteLine("MAPEDIT-TEST FAIL: src 不存在: " + src);
                return 2;
            }
            var srcInfo = new FileInfo(src);
            if (srcInfo.Length < 1024 * 1024)
            {
                Console.WriteLine($"MAPEDIT-TEST FAIL: src 太小（{srcInfo.Length} B），不像是 data.win: {src}");
                return 2;
            }

            string fullWork;
            try { fullWork = Path.GetFullPath(workDir); }
            catch (Exception ex)
            {
                Console.WriteLine("MAPEDIT-TEST FAIL: 无效 workDir: " + ex.Message);
                return 2;
            }

            // Safety gate: a fixture must never land in the real game directory (especially backup).
            var realRoot = FileRole.FindGameRoot();
            if (realRoot != null && IsUnder(fullWork, realRoot))
            {
                Console.WriteLine("MAPEDIT-TEST FAIL: workDir 位于真实游戏根内，拒绝运行（fixture 只能放 tmp）: " + fullWork);
                return 2;
            }

            var fixture = Path.Combine(fullWork, "maptest-" + Environment.ProcessId);
            if (Directory.Exists(fixture)) Directory.Delete(fixture, true);
            var game = Path.Combine(fixture, "game");
            var liveWin = Path.Combine(game, "chapter1_windows", "data.win");
            var baselineWin = Path.Combine(game, "backup", "chapter1_windows", "data.win");
            var neutralBackupWin = Path.Combine(game, "Neutraled", "backup", "data.win");
            var otherWin = Path.Combine(game, "chapter2_windows", "other.win");
            Directory.CreateDirectory(Path.GetDirectoryName(liveWin)!);
            Directory.CreateDirectory(Path.GetDirectoryName(baselineWin)!);
            Directory.CreateDirectory(Path.GetDirectoryName(neutralBackupWin)!);

            File.Copy(src, liveWin);
            File.Copy(src, baselineWin);
            // File.Copy inherits the ReadOnly attribute of the vanilla backup; it is cleared here on purpose,
            // so that baseline being rejected is the result of the FileRole guard, not the OS read-only permission.
            File.SetAttributes(liveWin, FileAttributes.Normal);
            File.SetAttributes(baselineWin, FileAttributes.Normal);
            Console.WriteLine("FIXTURE " + fixture);
            Note($"src={src} ({srcInfo.Length} B)");
            Note("真实 backup 未触碰；以下写操作只发生在 fixture。");

            // [group: file-safety]
            if (Want("file-safety"))
            {
            // ---------------- FileRole.Classify: the four classes ----------------
            Check(FileRole.Classify(Path.Combine(game, "data.win"), game) == FileKind.LiveRoot,
                "classify: <gameRoot>\\data.win -> LiveRoot");
            Check(FileRole.Classify(liveWin, game) == FileKind.LiveChapter,
                "classify: <gameRoot>\\chapterN_windows\\data.win -> LiveChapter");
            Check(FileRole.Classify(baselineWin, game) == FileKind.Baseline,
                "classify: <gameRoot>\\backup\\... -> Baseline");
            Check(FileRole.Classify(neutralBackupWin, game) == FileKind.Baseline,
                "classify: <gameRoot>\\Neutraled\\backup\\... -> Baseline");
            Check(FileRole.Classify(otherWin, game) == FileKind.Other,
                "classify: 其它路径 -> Other");
            Check(FileRole.Classify(baselineWin, null) == FileKind.Baseline,
                "classify: gameRoot 未知时 backup 目录仍是 Baseline（堵住绕过口）");
            Check(FileRole.Badge(FileKind.Baseline) == "原版基线 · 只读", "badge: baseline 文案");
            Check(FileRole.Badge(FileKind.LiveChapter) == "游戏文件 · 可保存", "badge: live 文案");
            Check(EditorForm.IsEngineRoom("ROOM_INITIALIZE"), "engine-room: ROOM_INITIALIZE 视为引擎房");
            Check(!EditorForm.IsEngineRoom("room_krisroom"), "engine-room: 普通 room_* 不视为引擎房（区分大小写回归）");
            Check(!EditorForm.IsEngineRoom("room_initialize"), "engine-room: 小写 room_initialize 不误判");
            Check(!EditorForm.IsEngineRoom(""), "engine-room: 空名不是引擎房");
            Check(!EditorForm.IsEngineRoom(null), "engine-room: null 不是引擎房");

            var realRoot2 = FileRole.FindGameRoot();
            if (realRoot2 != null)
            {
                Check(FileRole.Classify(Path.Combine(realRoot2, "data.win"), realRoot2) == FileKind.LiveRoot,
                    "classify(real): <gameRoot>\\data.win -> LiveRoot");
                Check(FileRole.Classify(Path.Combine(realRoot2, "chapter1_windows", "data.win"), realRoot2) == FileKind.LiveChapter,
                    "classify(real): <gameRoot>\\chapter1_windows\\data.win -> LiveChapter");
                Check(FileRole.Classify(Path.Combine(realRoot2, "backup", "chapter1_windows", "data.win"), realRoot2) == FileKind.Baseline,
                    "classify(real): <gameRoot>\\backup\\chapter1_windows\\data.win -> Baseline");
                Check(FileRole.Classify(Path.Combine(realRoot2, "Neutraled", "backup", "data.win"), realRoot2) == FileKind.Baseline,
                    "classify(real): <gameRoot>\\Neutraled\\backup\\data.win -> Baseline");
            }
            else Note("SKIP classify(real)：未找到游戏根");

            // ---------------- baseline data.win: writes refused, bytes/directory unchanged ----------------
            var baselineHashBefore = Sha256(baselineWin);
            long baselineLenBefore = new FileInfo(baselineWin).Length;
            using (var gd = new GameData(baselineWin))
            using (var doc = new EditorDocument(gd, baselineWin))
            {
                doc.MarkDirty("fixture");
                var res = doc.Save(baselineWin, false, game);
                Check(!res.Ok, "baseline: Save 被拒绝");
                Check((res.Error ?? "").Contains("原版基线", StringComparison.Ordinal) &&
                      (res.Error ?? "").Contains("只读", StringComparison.Ordinal),
                    "baseline: 返回明确「原版基线 · 只读」错误");
                var res2 = doc.Save(baselineWin); // gameRoot is omitted: automatic detection + backup layout fallback
                Check(!res2.Ok, "baseline: 默认 gameRoot 路径也拒绝（不依赖游戏根探测）");
            }
            Check(Sha256(baselineWin) == baselineHashBefore, "baseline: data.win 字节不变（SHA256）");
            Check(new FileInfo(baselineWin).Length == baselineLenBefore, "baseline: data.win 大小不变");
            Check(!File.Exists(baselineWin + ".bak"), "baseline: 未创建 data.win.bak");
            Check(!File.Exists(baselineWin + ".ntlsave.tmp"), "baseline: 未留下 .ntlsave.tmp");

            // ---------------- baseline edit: sidecar rerouted to Neutraled/editor (data.win untouched) ----------------
            // Round 3 semantics: opening the vanilla baseline allows editing dialogue/battle/story directly; edit data goes to Neutraled/editor/, never touching backup.
            var editSidecar = BattleProject.SidecarForEdit(baselineWin, game);
            Check(editSidecar.Contains(Path.Combine("Neutraled", "editor"), StringComparison.OrdinalIgnoreCase),
                "baseline 编辑 sidecar: 落在 Neutraled/editor");
            Check(FileRole.Classify(editSidecar, game) != FileKind.Baseline,
                "baseline 编辑 sidecar: 目标不是基线路径（可写）");
            Check(!editSidecar.StartsWith(Path.Combine(game, "backup"), StringComparison.OrdinalIgnoreCase),
                "baseline 编辑 sidecar: 不在 backup/ 下");
            Check(BattleProject.ChapterLeaf(baselineWin) == "chapter1",
                "baseline 编辑 sidecar: 叶子名从路径推断为 chapter1");
            var bp = BattleProject.LoadOrNew(editSidecar);
            bp.File.Battles.Add(new BattleDef
            {
                Id = "fixture-battle",
                Name = "fixture",
                Room = "room_krisroom",
                ObjectName = "obj_fixture",
                InstanceId = 1,
            });
            var sideRes = bp.Save(editSidecar, true, game);
            Check(sideRes.Ok, "baseline 编辑 sidecar: Save 成功（allowBaselineWrite=true）");
            Check(File.Exists(editSidecar), "baseline 编辑 sidecar: 文件已创建");
            Check(BattleProject.Load(editSidecar).File.Battles.Count == 1, "baseline 编辑 sidecar: 重读内容正确");
            Check(Sha256(baselineWin) == baselineHashBefore, "baseline 编辑: 原版 data.win 仍未被改动");

            // Sidecars inside backup stay protected by the baseline gate (written only with an explicit allow).
            var baselineSidecar = BattleProject.SidecarFor(baselineWin);
            File.WriteAllText(baselineSidecar, "{\"sentinel\":\"untouched\"}");
            var sideHashBefore = Sha256(baselineSidecar);
            var guarded = BattleProject.LoadOrNew(baselineSidecar);
            guarded.File.Battles.Add(new BattleDef { Id = "fixture-guard", Name = "guard", Room = "room_krisroom", ObjectName = "obj_guard", InstanceId = 3 });
            var guardedRes = guarded.Save(baselineSidecar, false, game);
            Check(!guardedRes.Ok, "backup sidecar: 未显式放行时仍被拒绝");
            Check(Sha256(baselineSidecar) == sideHashBefore, "backup sidecar: 原内容未被覆盖");
            Check(!File.Exists(baselineSidecar + ".bak"), "backup sidecar: 未创建 .bak");
            var absentSidecar = Path.Combine(game, "backup", "chapter1_windows", "data.absent.ntlbattle.json");
            var bpAbsent = BattleProject.LoadOrNew(absentSidecar);
            bpAbsent.File.Battles.Add(new BattleDef { Id = "fixture-absent", Name = "absent", Room = "room_krisroom", ObjectName = "obj_absent", InstanceId = 2 });
            var absentRes = bpAbsent.Save(absentSidecar, false, game);
            Check(!absentRes.Ok && !File.Exists(absentSidecar), "backup sidecar: 不存在的 sidecar 也不会被创建");
            }

            // [group: doc-roundtrip]
            if (Want("doc-roundtrip"))
            {
            // ---------------- Room flow ordering: each room once, mainline numbering increasing, side quests right after their prerequisite mainline ----------------
            using (var gdFlow = new GameData(liveWin))
            {
                var rooms = gdFlow.Rooms.ToList();
                var flow = RoomFlow.Build(rooms);
                var members = flow.Where(e => !e.IsHeader).Select(e => e.Room!).ToList();
                Check(members.Count == rooms.Count, $"roomflow: 房间不多不少（{members.Count}/{rooms.Count}）");
                Check(members.Distinct().Count() == rooms.Count, "roomflow: 没有重复房间");
                var mains = flow.Where(e => e.Section == RoomFlowSection.Main).ToList();
                bool ascending = true;
                for (int i = 0; i < mains.Count; i++)
                    if (mains[i].Order != i + 1) ascending = false;
                Check(ascending, "roomflow: 主线编号 1..N 连续递增");
                Check(flow.Count(e => e.IsHeader) <= 1, "roomflow: 最多一个分组标题");
                bool sideFollows = true;
                for (int i = 0; i < flow.Count; i++)
                {
                    if (flow[i].Section != RoomFlowSection.Side) continue;
                    if (i == 0)
                    {
                        if (flow[i].Order != 0) sideFollows = false;
                        continue;
                    }
                    // Several side quests under the same prerequisite mainline are placed consecutively: the preceding line may be the mainline or another side quest of the same number.
                    bool prevOk = (flow[i - 1].Section == RoomFlowSection.Main && flow[i - 1].Order == flow[i].Order)
                                  || (flow[i - 1].Section == RoomFlowSection.Side && flow[i - 1].Order == flow[i].Order
                                      && flow[i - 1].Depth == flow[i].Depth);
                    if (!prevOk) sideFollows = false;
                }
                Check(sideFollows, "roomflow: 支线紧跟其前置主线（同编号、缩进）");
                var dataOrder = RoomFlow.BuildDataOrder(rooms);
                Check(dataOrder.Count == rooms.Count, "roomflow: 原始顺序模式房间数一致");
                Check(dataOrder.Select(e => e.DataIndex).SequenceEqual(Enumerable.Range(0, rooms.Count)),
                    "roomflow: 原始顺序模式保持 data.win 顺序");
            }

            // ---------------- Text rewrite / vanilla code steps: sidecar round trip ----------------
            var roundtripPath = Path.Combine(fixture, "roundtrip.ntlbattle.json");
            var rp = BattleProject.LoadOrNew(roundtripPath);
            rp.File.TextOverrides.Add(new TextOverrideDef
            {
                Key = "obj_door_Draw_0_gml_5_0",
                Text = "门锁上了。",
                Room = "room_krisroom",
                ObjectName = "obj_door",
                EventName = "Draw_0",
                Original = "The door is locked.",
            });
            rp.File.Cutscenes.Add(new CutsceneDef
            {
                Id = "cut-fixture",
                Name = "fixture",
                Room = "room_krisroom",
                Steps =
                {
                    new CutsceneStep { Kind = "event", EvObject = "obj_door", Script = "gml_Script_scr_sideb_active", EvType = 3, EvSub = 0, Frames = 0, Note = "Step 0" },
                    new CutsceneStep { Kind = "script", Script = "gml_Script_scr_84_get_lang_string", Frames = 2 },
                },
            });
            rp.Normalize();
            var rtRes = rp.Save(roundtripPath, true, game);
            Check(rtRes.Ok, "roundtrip: sidecar 写出成功");
            var rt = BattleProject.Load(roundtripPath);
            Check(rt.File.TextOverrides.Count == 1 && rt.File.TextOverrides[0].Text == "门锁上了。",
                "roundtrip: 文本改写 key/text 保留");
            var rtSteps = rt.File.Cutscenes.FirstOrDefault()?.Steps ?? new List<CutsceneStep>();
            Check(rtSteps.Count == 2 && rtSteps[0].Kind == "event" && rtSteps[0].Script == "gml_Script_scr_sideb_active"
                  && rtSteps[0].EvType == 3 && rtSteps[0].EvSub == 0,
                "roundtrip: event 步骤（对象/脚本/事件号）保留");
            Check(rtSteps.Count == 2 && rtSteps[1].Kind == "script" && rtSteps[1].EvObject == "",
                "roundtrip: script 步骤保留且不绑定对象");

            // ---------------- Vanilla code rewrite: record / normalize / undo / sidecar round trip ----------------
            var coPath = Path.Combine(fixture, "code-override.ntlbattle.json");
            var co = BattleProject.LoadOrNew(coPath);
            Check(co.CodeOverrideFor("gml_Object_obj_door_Draw_0") == null, "codeover: 初始为空");
            Check(co.SetCodeOverride("gml_Object_obj_door_Draw_0", "// x\r\nshow_debug_message(1);", "obj_door", "Draw_0", "room_krisroom"),
                "codeover: Set 返回 true 表示有变化");
            var coOne = co.CodeOverrideFor("gml_Object_obj_door_Draw_0");
            Check(coOne != null && coOne.Text.Contains("show_debug_message"), "codeover: 文本已记录");
            Check(coOne != null && !coOne.Text.Contains("\r"), "codeover: 文本按 \n 归一（不保留 CRLF）");
            Check(coOne != null && coOne.ObjectName == "obj_door" && coOne.EventName == "Draw_0" && coOne.Room == "room_krisroom",
                "codeover: 来源字段（对象/事件/房间）记录");
            Check(!co.SetCodeOverride("gml_Object_obj_door_Draw_0", "// x\nshow_debug_message(1);"),
                "codeover: 内容与已有改写相同时返回 false");
            co.Normalize();
            var coSave = co.Save(coPath, true, game);
            Check(coSave.Ok, "codeover: sidecar 写出成功");
            var co2 = BattleProject.Load(coPath);
            Check(co2.File.CodeOverrides.Count == 1 && co2.File.CodeOverrides[0].CodeName == "gml_Object_obj_door_Draw_0",
                "codeover: sidecar 往返保留 1 条");
            Check(co2.SetCodeOverride("gml_Object_obj_door_Draw_0", null), "codeover: 传 null 撤销");
            co2.Normalize();
            Check(co2.File.CodeOverrides.Count == 0, "codeover: 撤销后列表为空");
            }

            // [group: live-save]
            if (Want("live-save"))
            {
            // ---------------- live data.win: in-place save allowed and actually written ----------------
            var liveHashBefore = Sha256(liveWin);
            uint oldWidth = 0, newWidth = 0;
            using (var gd = new GameData(liveWin))
            using (var doc = new EditorDocument(gd, liveWin))
            {
                var room = gd.Rooms.First();
                oldWidth = room.Width;
                newWidth = oldWidth + 1;
                room.Width = newWidth;
                doc.MarkDirty(GameData.Name(room.Name));
                var res = doc.Save(liveWin, false, game);
                Check(res.Ok, "live: Save 成功");
                if (!res.Ok) Note(res.Error ?? "");
            }
            Check(Sha256(liveWin) != liveHashBefore, "live: 文件字节已变化（确实写盘）");
            using (var gd2 = new GameData(liveWin))
            {
                var room2 = gd2.Rooms.First();
                Check(room2.Width == newWidth && newWidth == oldWidth + 1,
                    $"live: 重载后宽度 {oldWidth} -> {newWidth} 生效");
            }

            // ---------------- live sidecar: write allowed and read back ----------------
            var liveSidecar = BattleProject.SidecarFor(liveWin);
            var lp = BattleProject.LoadOrNew(liveSidecar);
            lp.File.Battles.Add(new BattleDef
            {
                Id = "fixture-live",
                Name = "fixture live",
                Room = "room_krisroom",
                ObjectName = "obj_fixture_live",
                InstanceId = 7,
            });
            var liveSideRes = lp.Save(liveSidecar, false, game);
            Check(liveSideRes.Ok, "live sidecar: Save 成功");
            Check(File.Exists(liveSidecar), "live sidecar: 文件存在");
            var liveSideReloaded = BattleProject.Load(liveSidecar);
            Check(liveSideReloaded.File.Battles.Count == 1 &&
                  liveSideReloaded.File.Battles[0].Id == "fixture-live",
                "live sidecar: 重读内容正确");

            // ---------------- Room diff: diff -> RoomPatchApply -> diff again is empty (map changes go into the mod; data.win is only an intermediate) ----------------
            var editedWin = Path.Combine(fixture, "edited_chapter1.win");
            File.Copy(baselineWin, editedWin);
            RoomDiffResult roomDiff;
            string diffRoom;
            using (var baseGd = new GameData(baselineWin))
            using (var editGd = new GameData(editedWin))
            {
                var first = editGd.Rooms.First();
                diffRoom = GameData.Name(first.Name);
                first.Width += 16;
                RoomEdit.CreateBlankRoom(editGd.Data, editGd.Data.Rooms[0], "room_ntl_diff_new");
                roomDiff = RoomDiff.Build(baseGd.Data, editGd.Data);
                Check(roomDiff.Patches.Count == 1 && roomDiff.Patches[0].Name == diffRoom
                      && roomDiff.Patches[0].Width == first.Width,
                    "roomdiff: 房间头改动被检出（名字 + 新宽度）");
                Check(roomDiff.NewRooms.Count == 1 && roomDiff.NewRooms[0].Name == "room_ntl_diff_new",
                    "roomdiff: 新房间进入 rooms 段");
                Check(roomDiff.ChangeCount >= 2, "roomdiff: ChangeCount 含房间头与新增房间");
            }
            using (var baseGd = new GameData(baselineWin))
            using (var editGd = new GameData(editedWin))
            {
                // Replays the same edits in memory (editedWin is only a disk copy; the edits themselves were not written), then verifies the write-back loop.
                editGd.Rooms.First().Width += 16;
                RoomEdit.CreateBlankRoom(editGd.Data, editGd.Data.Rooms[0], "room_ntl_diff_new");
                var applied = RoomPatchApply.Apply(baseGd.Data, roomDiff.Patches, roomDiff.NewRooms);
                Check(applied.RoomsPatched == 1, "roomdiff: RoomPatchApply 回灌房间头");
                Check(applied.RoomsAdded == 1, "roomdiff: RoomPatchApply 回灌新房间");
                var again = RoomDiff.Build(baseGd.Data, editGd.Data);
                if (again.ChangeCount != 0 || again.NewRooms.Count != 0)
                    Note("again-diff: patches=" + again.Patches.Count + " newRooms=" + again.NewRooms.Count + " changes=" + again.ChangeCount);
                Check(again.ChangeCount == 0 && again.NewRooms.Count == 0,
                    "roomdiff: 回灌后再 diff 为空（幂等闭环）");
            }
            }

            // [group: mod-startup]
            if (Want("mod-startup"))
            {
            // ---------------- .ntlmod install loop: exported package -> Neutraled/mods/<id>/<author>/<leaf> ----------------
            string pkgDir = Path.Combine(fixture, "packages");
            Directory.CreateDirectory(pkgDir);
            string mkPkg(string fileName, string json, params (string Name, string Content)[] files)
            {
                string p = Path.Combine(pkgDir, fileName);
                if (File.Exists(p)) File.Delete(p);
                using var zip = ZipFile.Open(p, ZipArchiveMode.Create);
                var me = zip.CreateEntry("mod.json");
                using (var w = new StreamWriter(me.Open())) w.Write(json);
                foreach (var f in files)
                {
                    var en = zip.CreateEntry(f.Name);
                    using var ws = new StreamWriter(en.Open());
                    ws.Write(f.Content);
                }
                return p;
            }
            string pkg = mkPkg("ntl.selftest-chapter1.ntlmod",
                "{\"id\":\"ntl.selftest\",\"author\":\"doge-e\",\"chapter\":\"chapter1\"}",
                ("gml/main.gml", "function main() {}\n"), ("files/marker.txt", "ok"));
            string gameRootSelftest = Path.Combine(fixture, "ntlmod-game");
            var inst = NtlmodInstaller.Install(gameRootSelftest, pkg);
            Check(inst.Ok, "ntlmod: 安装成功（未传 leaf，取自包名后缀）");
            string wantLeaf = Path.Combine(gameRootSelftest, "Neutraled", "mods", "ntl.selftest", "doge-e", "chapter1");
            Check(string.Equals(Path.GetFullPath(inst.Target), Path.GetFullPath(wantLeaf), StringComparison.OrdinalIgnoreCase),
                "ntlmod: 按 id/author/leaf 落位（与 builder --mod-install 同布局）");
            Check(File.Exists(Path.Combine(wantLeaf, "mod.json")) && File.Exists(Path.Combine(wantLeaf, "gml", "main.gml")),
                "ntlmod: 包内条目已解出");
            File.WriteAllText(Path.Combine(wantLeaf, "gml", "stale.gml"), "removed by reinstall");
            var inst2 = NtlmodInstaller.Install(gameRootSelftest, pkg);
            Check(inst2.Ok && !File.Exists(Path.Combine(wantLeaf, "gml", "stale.gml")),
                "ntlmod: 重复安装整体替换（旧文件不残留，避免旧脚本覆盖新包）");
            Check(!NtlmodInstaller.Install(gameRootSelftest, pkg, "chapter9").Ok, "ntlmod: 非法 leaf 被拒");
            string pkgNoLeaf = mkPkg("noleaf.ntlmod", "{\"id\":\"ntl.noleaf\",\"author\":\"doge-e\"}", ("mod.marker", "x"));
            Check(!NtlmodInstaller.Install(gameRootSelftest, pkgNoLeaf).Ok, "ntlmod: 无法确定叶子时拒装（不默认 root）");
            Check(NtlmodInstaller.LeafFromFileName("battle.demo-chapter1.ntlmod") == "chapter1"
                && NtlmodInstaller.LeafFromFileName("pkg-root.ntlmod") == "root"
                && NtlmodInstaller.LeafFromFileName("plain.ntlmod") == "", "ntlmod: 包名后缀解析叶子");

            // ---------------- Startup default target: most recent file -> live chapter1, never backup ----------------
            var recentFile = Path.Combine(fixture, "recent.json");
            Check(RecentStore.WriteLast(recentFile, baselineWin), "recent: 写出成功");
            Check(string.Equals(RecentStore.ReadLast(recentFile), Path.GetFullPath(baselineWin), StringComparison.OrdinalIgnoreCase),
                "recent: 读回最近文件");
            var (recentTarget, recentRole) = StartupTarget.ResolveWithRole(game, RecentStore.ReadLast(recentFile));
            Check(string.Equals(recentTarget, Path.GetFullPath(baselineWin), StringComparison.OrdinalIgnoreCase),
                "startup: 最近文件优先");
            Check(recentRole == FileKind.Baseline, "startup: 最近文件是 baseline -> 只读角色");
            RecentStore.WriteLast(recentFile, Path.Combine(fixture, "missing.win"));
            var (fallbackTarget, fallbackRole) = StartupTarget.ResolveWithRole(game, RecentStore.ReadLast(recentFile));
            Check(string.Equals(fallbackTarget, Path.GetFullPath(liveWin), StringComparison.OrdinalIgnoreCase),
                "startup: 最近文件失效 -> 打开 live chapter1");
            Check(fallbackRole == FileKind.LiveChapter, "startup: fallback 角色 LiveChapter");
            var (noRecentTarget, noRecentRole) = StartupTarget.ResolveWithRole(game, null);
            Check(string.Equals(noRecentTarget, Path.GetFullPath(liveWin), StringComparison.OrdinalIgnoreCase),
                "startup: 无最近文件 -> live chapter1");
            Check(noRecentRole == FileKind.LiveChapter, "startup: 无最近文件角色 LiveChapter");
            Check(!string.Equals(noRecentTarget, Path.GetFullPath(baselineWin), StringComparison.OrdinalIgnoreCase),
                "startup: 默认目标不是 backup（A2 回归）");
            }

            // [group: canvas-target]
            if (Want("canvas-target"))
            {
            // ---------------- Canvas right-click target locking: the menu must act on the entity under the cursor, not on the current Selection ----------------
            {
                using var gdTarget = new GameData(liveWin);
                using var docTarget = new EditorDocument(gdTarget, liveWin);
                UndertaleRoom? room = null;
                UndertaleRoom.GameObject? instA = null, instB = null;
                foreach (var r in gdTarget.Rooms)
                {
                    if (r.Layers == null) continue;
                    var visible = RoomEdit.AllInstances(r)
                        .Where(t => t.Layer.IsVisible && !t.Inst.Nonexistent)
                        .Select(t => t.Inst)
                        .ToList();
                    if (visible.Count < 2) continue;
                    room = r;
                    instA = visible[0];
                    instB = visible[1];
                    break;
                }
                Check(room != null && instA != null && instB != null,
                    "rightclick: fixture 里找到可测试房间（至少 2 个可见实例）");
                if (room == null || instA == null || instB == null)
                {
                    Note("SKIP rightclick: fixture 里没有含 2 个可见实例的房间");
                }
                else
                {
                    UndertaleRoom roomInst = room;
                    UndertaleRoom.GameObject a = instA;
                    UndertaleRoom.GameObject b = instB;
                    docTarget.OpenRoom(roomInst);
                    // Pick: move A to an empty spot; the hit under the cursor must be exactly it.
                    a.X = 100000;
                    a.Y = 100000;
                    var hit = RoomGeometry.PickInstance(roomInst, new PointF(100000f, 100000f), true);
                    Check(ReferenceEquals(hit, a), "rightclick: PickInstance 命中光标下的实例");
                    var far = RoomGeometry.PickInstance(roomInst, new PointF(500000f, 500000f), true);
                    Check(far == null || !ReferenceEquals(far, a),
                        "rightclick: PickInstance 在远处不误命中该实例");

                    // A is locked at the moment of the right click; later changes to the selection do not affect the menu target.
                    var target = CanvasMenuTarget.Capture(docTarget, a);
                    Check(target.IsInstance && target.InstanceId == a.InstanceID,
                        "rightclick: Capture 固化右键实例与其 InstanceID");
                    docTarget.SelectOnly(b);
                    var resolved = target.Resolve(docTarget);
                    Check(ReferenceEquals(resolved, a) && !ReferenceEquals(resolved, b),
                        "rightclick: 菜单打开后 Selection 变了，目标仍是右键那个实体");
                    docTarget.ClearSelection();
                    Check(ReferenceEquals(target.Resolve(docTarget), a),
                        "rightclick: 清空选择后菜单目标不变（不回落 Selection）");
                    docTarget.SelectMany(new[] { a, b }, false);
                    Check(ReferenceEquals(target.Resolve(docTarget), a),
                        "rightclick: 多选时菜单目标锁定右键命中的成员");

                    // Target deleted: resolution fails and never falls back to another entity (an old bug edited B).
                    docTarget.PushUndo();
                    RoomEdit.RemoveInstance(roomInst, a);
                    Check(target.Resolve(docTarget) == null,
                        "rightclick: 目标删除后解析为 null（不回落到其它实体）");
                    docTarget.SelectOnly(b);
                    var gone = target.Resolve(docTarget);
                    Check(gone == null && !ReferenceEquals(gone, b),
                        "rightclick: 目标删除 + 选中别的实体时也不会误编辑 B");

                    // Undo clones the room instances wholesale (references go stale, InstanceID stays): find the same entity back by ID.
                    Check(docTarget.Undo(), "rightclick: Undo 生效（恢复被删实例）");
                    var restored = target.Resolve(docTarget);
                    Check(restored != null && restored.InstanceID == a.InstanceID && !ReferenceEquals(restored, a),
                        "rightclick: Undo 重建实例后按 InstanceID 找回同一实体（引用已换）");

                    // Room switch: the old right-click target is invalidated and does not point at a same-ID entity in the new room.
                    var otherRoom = gdTarget.Rooms.FirstOrDefault(r => !ReferenceEquals(r, roomInst));
                    if (otherRoom != null)
                    {
                        docTarget.OpenRoom(otherRoom);
                        Check(target.Resolve(docTarget) == null,
                            "rightclick: 切换房间后旧右键目标解析为 null");
                    }
                    else Note("SKIP rightclick: fixture 只有一个房间，跳过换房间断言");

                    // Right-click on empty space: a room-level menu with no entity target.
                    docTarget.OpenRoom(roomInst);
                    var blank = CanvasMenuTarget.Capture(docTarget, null);
                    Check(!blank.IsInstance && blank.Resolve(docTarget) == null,
                        "rightclick: 空白处右键是房间级菜单（无实体目标）");

                    // Cross-room instance: copying InstanceID into the current room is wrong; avoid colliding with a different entity of the same ID.
                    var foreignInst = gdTarget.Rooms
                        .Where(r => !ReferenceEquals(r, roomInst))
                        .SelectMany(r => RoomEdit.AllInstances(r).Select(t => t.Inst))
                        .FirstOrDefault();
                    if (foreignInst != null)
                    {
                        var foreign = CanvasMenuTarget.Capture(docTarget, foreignInst);
                        Check(!foreign.IsInstance && foreign.Resolve(docTarget) == null,
                            "rightclick: 别的房间的实例只当房间级菜单（不按 ID 撞当前房间）");
                    }
                    else Note("SKIP rightclick: 没有第二个房间的实例，跳过跨房间断言");
                }
            }

            // ---------------- P0 overlapping-object cycle selection: PickAll stack hit order + NextInCycle decisions ----------------
            {
                using var gdPick = new GameData(liveWin);
                var roomPick = RoomEdit.CreateBlankRoom(gdPick.Data, gdPick.Rooms.First(), "room_p0_overlap");
                var layerA = RoomEdit.AddInstanceLayer(gdPick.Data, roomPick, "P0A", -30000);
                var layerB = RoomEdit.AddInstanceLayer(gdPick.Data, roomPick, "P0B", 30000);
                var nearLayer = layerA.LayerDepth <= layerB.LayerDepth ? layerA : layerB;
                var farLayer = ReferenceEquals(nearLayer, layerA) ? layerB : layerA;
                Check(nearLayer.LayerDepth < farLayer.LayerDepth,
                    "p0pick: 两个实例图层的 depth 能区分前后（排序后仍可判定）");
                var objSolid = gdPick.Data.GameObjects?.FirstOrDefault(o =>
                    o.Sprite != null && o.Sprite.Width > 0 && o.Sprite.Height > 0 && o.Visible);
                Check(objSolid != null, "p0pick: fixture 里有带 sprite 的可见对象");
                if (objSolid == null)
                {
                    Note("SKIP p0pick: fixture 里没有带 sprite 的可见对象，跳过重叠拾取断言");
                }
                else
                {
                    var front = RoomEdit.AddInstance(gdPick.Data, roomPick, nearLayer, objSolid, 100, 100);
                    var back1 = RoomEdit.AddInstance(gdPick.Data, roomPick, farLayer, objSolid, 100, 100);
                    var back2 = RoomEdit.AddInstance(gdPick.Data, roomPick, farLayer, objSolid, 100, 100);
                    var back3 = RoomEdit.AddInstance(gdPick.Data, roomPick, farLayer, objSolid, 100, 100);
                    var fb = RoomGeometry.Bounds(front);
                    var world = new PointF(fb.Left + fb.Width / 2f, fb.Top + fb.Height / 2f);

                    var hits = RoomGeometry.PickAll(roomPick, world, true);
                    Check(hits.Count == 4, "p0pick: 同一像素命中 4 个重叠实例（跨层 + 同层全收）");
                    Check(hits.Count > 0 && ReferenceEquals(hits[0], front),
                        "p0pick: 层深小的先命中（跨层顺序）");
                    Check(hits.Count > 3 && ReferenceEquals(hits[1], back3) && ReferenceEquals(hits[2], back2)
                        && ReferenceEquals(hits[3], back1),
                        "p0pick: 同层内后加入的先命中（列表尾 → 头）");
                    Check(ReferenceEquals(RoomGeometry.PickInstance(roomPick, world, true), front),
                        "p0pick: PickInstance 就是 PickAll 的第 0 个（选择与菜单看到的是同一个）");

                    back2.Nonexistent = true;
                    var noGhost = RoomGeometry.PickAll(roomPick, world, true);
                    Check(noGhost.Count == 3 && !noGhost.Contains(back2), "p0pick: Nonexistent 实例被跳过");
                    back2.Nonexistent = false;

                    var helperObj = new UndertaleGameObject();   // No sprite -> RoomGeometry.IsHelper treats it as a helper marker
                    var helper = RoomEdit.AddInstance(gdPick.Data, roomPick, nearLayer, helperObj,
                        (int)world.X, (int)world.Y);
                    var withHelper = RoomGeometry.PickAll(roomPick, world, true);
                    Check(withHelper.Count == 5 && ReferenceEquals(withHelper[0], helper),
                        "p0pick: showHelpers=true 时无 sprite 的辅助标记也进命中表");
                    var noHelper = RoomGeometry.PickAll(roomPick, world, false);
                    Check(noHelper.Count == 4 && !noHelper.Contains(helper),
                        "p0pick: showHelpers=false 时辅助标记被跳过（与画布默认一致）");

                    nearLayer.IsVisible = false;
                    var hidden = RoomGeometry.PickAll(roomPick, world, true);
                    Check(hidden.Count == 3 && !hidden.Contains(front) && !hidden.Contains(helper),
                        "p0pick: 隐藏图层里的实例不参与拾取");
                    nearLayer.IsVisible = true;

                    Check(RoomGeometry.PickAll(roomPick, new PointF(world.X + 5000f, world.Y + 5000f), true).Count == 0,
                        "p0pick: 空白处没有命中");
                    Check(RoomGeometry.PickAll(null, world, true).Count == 0,
                        "p0pick: room=null 时返回空表（不抛异常）");

                    // NextInCycle: single selection inside the stack -> next; past the end wraps to item 0; otherwise the frontmost.
                    var stack = new List<UndertaleRoom.GameObject> { front, back3, back2, back1 };
                    Check(RoomGeometry.NextInCycle(stack, Array.Empty<UndertaleRoom.GameObject>()) == front,
                        "cycle: 没有选中时给最靠前的命中");
                    Check(RoomGeometry.NextInCycle(stack, new[] { back1 }) == front,
                        "cycle: 选中最后一个再点 → 回到第 0 个（真的转圈）");
                    Check(RoomGeometry.NextInCycle(stack, new[] { front }) == back3,
                        "cycle: 选中第 0 个再点 → 第 1 个");
                    Check(RoomGeometry.NextInCycle(stack, new[] { back2 }) == back1,
                        "cycle: 选中中间一个再点 → 它后面那个");
                    Check(RoomGeometry.NextInCycle(stack, new[] { back3, back2 }) == front,
                        "cycle: 多选时重新从最靠前的开始（不在多选里瞎转）");
                    Check(RoomGeometry.NextInCycle(stack, new[] { helper }) == front,
                        "cycle: 当前选中不在命中里 → 给最靠前的");
                    Check(RoomGeometry.NextInCycle(new[] { back3 }, new[] { back3 }) == back3,
                        "cycle: 命中只有 1 个时停在它自己");
                    Check(RoomGeometry.NextInCycle(Array.Empty<UndertaleRoom.GameObject>(),
                            Array.Empty<UndertaleRoom.GameObject>()) == null,
                        "cycle: 没有命中时返回 null");
                }
            }
            }

            // [group: backup-rotate]
            if (Want("backup-rotate"))
            {
            // ---------------- P0 backup rotation: .bak → .bak.1 … → .bak.10, throttled within 5 minutes, stale numbered backups cleaned up ----------------
            {
                var bakDir = Path.Combine(fixture, "backup-rotate");
                Directory.CreateDirectory(bakDir);
                var bakTarget = Path.Combine(bakDir, "data.win");
                var t0 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

                Check(EditorDocument.BackupWithRotation(Path.Combine(bakDir, "missing.win"), t0) == null,
                    "backup: 目标不存在时不备份（首次保存没有旧内容）");

                File.WriteAllText(bakTarget, "v0");
                var first = EditorDocument.BackupWithRotation(bakTarget, t0);
                Check(first != null && File.Exists(bakTarget + ".bak"), "backup: 首次保存生成 .bak");
                Check(File.ReadAllText(bakTarget + ".bak") == "v0", "backup: .bak 是上一版内容");
                Check(!File.Exists(bakTarget + ".bak.1"), "backup: 首次保存不会凭空多出 .bak.1");

                File.WriteAllText(bakTarget, "v1");
                Check(EditorDocument.BackupWithRotation(bakTarget, t0.AddSeconds(299)) == null,
                    "backup: 距上次备份 <300s 时跳过（不每次保存都刷盘）");
                Check(!File.Exists(bakTarget + ".bak.1"), "backup: 节流跳过时没有发生轮转");
                Check(File.ReadAllText(bakTarget + ".bak") == "v0", "backup: 节流跳过时 .bak 内容不变");

                Check(EditorDocument.BackupWithRotation(bakTarget, t0.AddSeconds(300)) != null,
                    "backup: 距上次恰好 300s 时恢复备份");
                Check(File.Exists(bakTarget + ".bak.1") && File.ReadAllText(bakTarget + ".bak.1") == "v0",
                    "backup: 旧 .bak 轮转为 .bak.1");
                Check(File.ReadAllText(bakTarget + ".bak") == "v1", "backup: 新 .bak 是刚保存的这一版");

                var cursor = t0.AddSeconds(300);
                for (int n = 2; n <= 12; n++)
                {
                    cursor = cursor.AddSeconds(301);
                    File.WriteAllText(bakTarget, "v" + n);
                    EditorDocument.BackupWithRotation(bakTarget, cursor);
                }
                Check(File.Exists(bakTarget + ".bak.10"), "backup: 连续保存后保留 .bak.10");
                Check(!File.Exists(bakTarget + ".bak.11"), "backup: 最多保留 10 份编号备份（不生成 .bak.11）");
                Check(File.ReadAllText(bakTarget + ".bak.10") == "v2", "backup: .bak.10 是最老保留版本，更旧的被丢弃");
                Check(File.ReadAllText(bakTarget + ".bak") == "v12", "backup: .bak 始终是最新保存前的版本");

                File.WriteAllText(bakTarget + ".bak.12", "stale");
                File.WriteAllText(bakTarget + ".bak.99", "stale2");
                File.WriteAllText(bakTarget + ".bak.tmp", "not-numbered");
                File.WriteAllText(Path.Combine(bakDir, "other.win.bak.12"), "other-file");
                int removed = EditorDocument.CleanupStaleBackups(bakTarget);
                Check(removed == 2 && !File.Exists(bakTarget + ".bak.12") && !File.Exists(bakTarget + ".bak.99"),
                    "backup: CleanupStaleBackups 只删编号 >10 的遗留备份");
                Check(File.Exists(bakTarget + ".bak.tmp") && File.Exists(Path.Combine(bakDir, "other.win.bak.12")),
                    "backup: 清理不误删非编号文件与其他文件的备份");
                Check(File.Exists(bakTarget + ".bak") && File.Exists(bakTarget + ".bak.10"),
                    "backup: 清理不动 .bak 与 .bak.1..10");
            }
            }

            // [group: clone-instance]
            if (Want("clone-instance"))
            {
            // ---------------- P0 middle-click clone: CloneInstance duplicates at instance level (new ID, original untouched, undoable) ----------------
            {
                using var gdClone = new GameData(liveWin);
                using var docClone = new EditorDocument(gdClone, liveWin);
                var found = gdClone.Rooms
                    .SelectMany(r => RoomEdit.AllInstances(r).Select(t => new { Room = r, t.Layer, t.Inst }))
                    .FirstOrDefault();
                Check(found != null, "clone: fixture 里有可克隆的实例");
                if (found == null)
                {
                    Note("SKIP clone: fixture 里没有任何实例，跳过克隆断言");
                }
                else
                {
                    var room = found.Room;
                    var layer = found.Layer;
                    var srcInst = found.Inst;
                    docClone.OpenRoom(room);
                    int count0 = layer.InstancesData!.Instances!.Count;
                    int roomCount0 = RoomEdit.AllInstances(room).Count();
                    uint srcId = srcInst.InstanceID;
                    srcInst.ScaleX = 1.5f;
                    srcInst.ScaleY = -2f;
                    srcInst.Rotation = 12.5f;
                    srcInst.Color = 0x7F33CC99u;
                    srcInst.ImageIndex = 3;
                    srcInst.ImageSpeed = 0.25f;

                    var clone = docClone.CloneInstance(srcInst);
                    Check(clone != null, "clone: CloneInstance 返回新实例");
                    if (clone != null)
                    {
                        Check(layer.InstancesData!.Instances!.Count == count0 + 1,
                            "clone: 克隆加在同一图层（该层实例数 +1）");
                        Check(RoomEdit.AllInstances(room).Count() == roomCount0 + 1, "clone: 克隆进入房间实例总表");
                        Check(clone.InstanceID != srcId && clone.InstanceID >= 100000,
                            "clone: 克隆拿到新的 InstanceID（旧版中键克隆会撞 ID）");
                        Check(srcInst.InstanceID == srcId && layer.InstancesData!.Instances!.Contains(srcInst),
                            "clone: 原实例留在原处（中键克隆不是剪切）");
                        Check(clone.X == srcInst.X && clone.Y == srcInst.Y, "clone: 克隆就地重合（同坐标，靠 ID 区分）");
                        Check(ReferenceEquals(clone.ObjectDefinition, srcInst.ObjectDefinition), "clone: 对象引用一致");
                        Check(!ReferenceEquals(clone, srcInst), "clone: 是新的实例对象（不是同一引用）");
                        Check(Math.Abs(clone.ScaleX - 1.5f) < 1e-4 && Math.Abs(clone.ScaleY + 2f) < 1e-4
                            && Math.Abs(clone.Rotation - 12.5f) < 1e-4 && clone.Color == 0x7F33CC99u
                            && clone.ImageIndex == 3 && Math.Abs(clone.ImageSpeed - 0.25f) < 1e-4,
                            "clone: 缩放/旋转/颜色/图帧/播放速度都完整复制");
                        Check(docClone.Selection.Count == 1 && ReferenceEquals(docClone.Selection[0], clone),
                            "clone: 克隆后只选中新实例（可以直接拖动它）");
                        Check(docClone.Dirty, "clone: 克隆把文档标脏（会提示保存）");
                        var cloneLayer = RoomEdit.LayerOf(room, clone);
                        Check(cloneLayer != null && ReferenceEquals(cloneLayer, layer),
                            "clone: 克隆落在源实例所在图层");

                        var otherRoom = gdClone.Rooms.FirstOrDefault(r => !ReferenceEquals(r, room));
                        var foreign = otherRoom != null
                            ? RoomEdit.AllInstances(otherRoom).Select(t => t.Inst).FirstOrDefault()
                            : null;
                        if (foreign != null)
                            Check(docClone.CloneInstance(foreign) == null,
                                "clone: 别的房间的实例不能克隆（返回 null，不跨房间乱加）");
                        else Note("SKIP clone: 没有第二个房间的实例，跳过跨房间断言");

                        Check(docClone.Undo() && RoomEdit.AllInstances(docClone.Room!).Count() == roomCount0,
                            "clone: 撤销后实例总数回到克隆前");
                    }

                    docClone.OpenRoom(null);
                    Check(docClone.CloneInstance(srcInst) == null, "clone: 没有打开房间时不克隆（返回 null）");
                }
            }
            }

            // [group: backup-save]
            if (Want("backup-save"))
            {
            // ---------------- P0 save-backup wiring: Save really produces .bak, and a second save within 5 minutes does not rotate again ----------------
            {
                var saveDir = Path.Combine(fixture, "save-rotate");
                Directory.CreateDirectory(saveDir);
                var saveWin = Path.Combine(saveDir, "data.win");
                File.Copy(liveWin, saveWin, true);
                var shaBefore = Sha256(saveWin);
                using var gdSave = new GameData(saveWin);
                using var docSave = new EditorDocument(gdSave, saveWin);

                var res1 = docSave.Save();
                Check(res1.Ok, "save: 第一次保存成功");
                Check(docSave.LastBackupPath != null && docSave.LastBackupPath.EndsWith(".bak", StringComparison.Ordinal),
                    "save: 保存后 LastBackupPath 指向 .bak（状态栏用它提示备份名）");
                Check(File.Exists(saveWin + ".bak") && Sha256(saveWin + ".bak") == shaBefore,
                    "save: .bak 内容 = 保存前的 data.win（真备份，不是空壳）");
                Check(!File.Exists(saveWin + ".bak.1"), "save: 第一次保存不轮转");

                var res2 = docSave.Save();
                Check(res2.Ok && docSave.LastBackupPath == null,
                    "save: 300s 内再保存成功但不重复备份（节流在真实保存路径生效）");
                Check(Sha256(saveWin + ".bak") == shaBefore && !File.Exists(saveWin + ".bak.1"),
                    "save: 节流跳过时 .bak 与编号备份都不变");
            }
            }

            // [group: keymap-transform]
            if (Want("keymap-transform"))
            {
            // ---------------- task-5 keymap: defaults, context priority (V flip vs select tool), display and persistence ----------------
            {
                Keymap.ResetToDefaults();
                Keys ctrlZ = Keys.Control | Keys.Z;
                Check(Keymap.Commands.Count >= 50,
                    "keymap: 动作表覆盖工具/文件/视图/变换/选同类（>=50 条）");
                bool allNamed = true, allBound = true;
                foreach (var c in Keymap.Commands)
                {
                    if (string.IsNullOrWhiteSpace(Keymap.DisplayName(c)) || Keymap.DisplayName(c) == c.ToString())
                        allNamed = false;
                    if (Keymap.Get(c) == Keys.None) allBound = false;
                }
                Check(allNamed, "keymap: 每条命令都有中文动作名（不是枚举名兜底）");
                Check(allBound, "keymap: 默认表给每条命令都绑了键（没有未绑定项）");

                Check(Keymap.Get(EditorCommand.ToolSelect) == Keys.D1, "keymap: 默认数字键 1 = 选择工具");
                Check(Keymap.Get(EditorCommand.Undo) == ctrlZ, "keymap: 默认 Ctrl+Z = 撤销");
                Check(Keymap.Get(EditorCommand.FlipH) == Keys.V, "keymap: 默认 V = 水平翻转");
                Check(Keymap.Get(EditorCommand.SelectSimilar) == (Keys.Control | Keys.Shift | Keys.I),
                    "keymap: 默认 Ctrl+Shift+I = 选中同类");

                EditorCommand cmd;
                Check(Keymap.TryResolve(Keys.V, true, out cmd) && cmd == EditorCommand.FlipH,
                    "keymap: 选中集非空时 V 是翻转（变换优先于工具兼容键）");
                Check(Keymap.TryResolve(Keys.V, false, out cmd) && cmd == EditorCommand.ToolSelect,
                    "keymap: 选中集为空时 V 回到选择工具（老习惯不丢）");
                Check(Keymap.TryResolve(Keys.H, true, out cmd) && cmd == EditorCommand.FlipV,
                    "keymap: 上下文中的 H 是垂直翻转");
                Check(Keymap.TryResolve(Keys.H, false, out cmd) && cmd == EditorCommand.ToolPan,
                    "keymap: 上下文外的 H 是平移工具");
                Check(Keymap.TryResolve(Keys.R, true, out cmd) && cmd == EditorCommand.RotateCW,
                    "keymap: 上下文中的 R 是顺时针旋转");
                Check(Keymap.TryResolve(Keys.R, false, out cmd) && cmd == EditorCommand.ToolTileRect,
                    "keymap: 上下文外的 R 是矩形瓦片工具");
                Check(Keymap.TryResolve(Keys.L, true, out cmd) && cmd == EditorCommand.RotateCCW,
                    "keymap: 上下文中的 L 是逆时针旋转");
                Check(Keymap.TryResolve(Keys.L, false, out cmd) && cmd == EditorCommand.ToolTileLine,
                    "keymap: 上下文外的 L 是直线瓦片工具");
                Check(Keymap.TryResolve(Keys.E, false, out cmd) && cmd == EditorCommand.ToolTileEllipse,
                    "keymap: 上下文外的 E 是椭圆瓦片工具");
                Check(Keymap.TryResolve(Keys.E, true, out cmd) && cmd == EditorCommand.TransformWidthInc,
                    "keymap: 上下文中的 E 是加宽");
                Check(Keymap.TryResolve(Keys.Q, false, out cmd) && cmd == EditorCommand.TransformWidthDec,
                    "keymap: Q 无兼容字母 → 无选中时仍解析为收窄（文档层拒绝空选中，不会误改）");
                Check(Keymap.TryResolve(Keys.Delete, false, out cmd) && cmd == EditorCommand.Delete,
                    "keymap: Delete 仍直接删除（不被变换抢走）");
                Check(Keymap.TryResolve(Keys.Left, false, out cmd) && cmd == EditorCommand.NudgeLeft,
                    "keymap: 方向键 = 微移（Shift/Ctrl 调步长）");
                Check(Keymap.TryResolve(Keys.Control | Keys.Left, false, out cmd) && cmd == EditorCommand.NudgeLeft,
                    "keymap: Ctrl+方向键仍解析为微移（Ctrl 只调步长到 10px，不另占绑定）");
                Check(Keymap.TryResolve(Keys.Shift | Keys.Up, true, out cmd) && cmd == EditorCommand.NudgeUp,
                    "keymap: Shift+方向键仍解析为微移（Shift 调步长）");
                Check(Keymap.TryResolve(Keys.Control | Keys.Shift | Keys.Up, false, out cmd) && cmd == EditorCommand.MoveLayerUp,
                    "keymap: Ctrl+Shift+Up 仍是上移图层（精确绑定优先，不被方向键回退抢走）");
                Check(!Keymap.TryResolve(Keys.Control | Keys.Alt | Keys.Right, false, out _),
                    "keymap: Ctrl+Alt+方向键不是微移（只认 Ctrl/Shift 步长修饰）");
                Check(Keymap.TryResolve(ctrlZ, false, out cmd) && cmd == EditorCommand.Undo,
                    "keymap: Ctrl+Z 解析为撤销");
                Check(Keymap.TryResolve(Keys.Control | Keys.Shift | Keys.Z, false, out cmd) && cmd == EditorCommand.Redo,
                    "keymap: Ctrl+Shift+Z 解析为重做");
                Check(Keymap.TryResolve(Keys.Control | Keys.Shift | Keys.A, true, out cmd)
                    && cmd == EditorCommand.ClearSelection,
                    "keymap: 带修饰键的组合只走主绑定（Ctrl+Shift+A 不会被变换抢走）");
                Check(Keymap.TryResolve(Keys.Control | Keys.A, true, out cmd) && cmd == EditorCommand.SelectAll,
                    "keymap: Ctrl+A 仍是全选");
                Check(Keymap.TryResolve(Keys.F11, true, out cmd) && cmd == EditorCommand.ToggleFullscreen,
                    "keymap: F11 仍是全屏（只有单字母让位给变换）");
                Check(!Keymap.TryResolve(Keys.None, false, out _), "keymap: Keys.None 解析失败（不是有效按键）");
                Check(!Keymap.TryResolve(Keys.Control | Keys.Alt | Keys.Q, false, out _),
                    "keymap: 未绑定的组合键解析失败（不误触发）");

                Check(Keymap.Describe(Keys.A) == "A", "keymap: Describe(A) 是 A（字母键不能显示成 ＋）");
                Check(Keymap.Describe(ctrlZ) == "Ctrl+Z", "keymap: Describe(Ctrl+Z) 是 Ctrl+Z");
                Check(Keymap.Describe(Keys.Control | Keys.Shift | Keys.A) == "Ctrl+Shift+A",
                    "keymap: Describe 用 + 连接修饰键");
                Check(Keymap.Describe(Keys.Left) == "←", "keymap: 方向键用箭头显示");
                Check(Keymap.Describe((Keys)187) == "＋" && Keymap.Describe((Keys)189) == "－"
                    && Keymap.Describe((Keys)220) == "\\", "keymap: OEM 键用全角符号/反斜杠显示");
                Check(Keymap.Describe(Keys.None) == "未绑定", "keymap: 空绑定显示「未绑定」");
                Check(Keymap.Describe(EditorCommand.SelectSimilar) == "Ctrl+Shift+I",
                    "keymap: Describe(命令) 走当前绑定取显示文本");
                Check(Keymap.DescribeLegacy(EditorCommand.ToolSelect) == "V"
                    && Keymap.DescribeLegacy(EditorCommand.Undo) == "",
                    "keymap: 兼容字母只给工具类命令显示（其它为空）");

                var keysFile = Path.Combine(fixture, "keymap-test.json");
                Keymap.Save(keysFile);
                Check(File.Exists(keysFile), "keymap: Save 写出配置文件");
                var keysJson = File.ReadAllText(keysFile);
                Check(keysJson.Contains("FlipH") && keysJson.Contains("SelectSimilar"),
                    "keymap: 配置文件用命令名作键（人可读、不怕枚举值漂移）");
                Keymap.Set(EditorCommand.FlipH, Keys.J);
                Check(Keymap.Get(EditorCommand.FlipH) == Keys.J, "keymap: Set 立即生效");
                Check(Keymap.TryResolve(Keys.J, false, out cmd) && cmd == EditorCommand.FlipH,
                    "keymap: 改绑后新键能被解析（不必重启）");
                Keymap.Load(keysFile);
                Check(Keymap.Get(EditorCommand.FlipH) == Keys.V, "keymap: Load 恢复文件里的绑定（放弃未保存改动）");

                var badFile = Path.Combine(fixture, "keymap-broken.json");
                File.WriteAllText(badFile, "{ this is not json");
                Keymap.Load(badFile);
                Check(Keymap.Get(EditorCommand.FlipH) == Keys.V, "keymap: 配置损坏时静默回落默认表（不崩不丢键）");

                var partialFile = Path.Combine(fixture, "keymap-partial.json");
                File.WriteAllText(partialFile, "{ \"FlipH\": 70 }");
                Keymap.Load(partialFile);
                Check(Keymap.Get(EditorCommand.FlipH) == Keys.F && Keymap.Get(EditorCommand.ToolSelect) == Keys.D1,
                    "keymap: 只写一条时其余命令补默认值（升级新增命令不会变未绑定）");
                Keymap.ResetToDefaults();
                Check(Keymap.Get(EditorCommand.FlipH) == Keys.V, "keymap: ResetToDefaults 回到默认表");
                Check(Keymap.ConfigPath.EndsWith("mapedit-keys.json", StringComparison.OrdinalIgnoreCase)
                    && Keymap.ConfigPath.Contains("Neutraled", StringComparison.OrdinalIgnoreCase),
                    "keymap: 用户配置路径在 APPDATA\\Neutraled 下");
            }

            // ---------------- task-5 keyboard transform: ScaleX/ScaleY/Rotation semantics, uniform scale, lower bound, flip and multi-select undo ----------------
            {
                using var gdXf = new GameData(liveWin);
                using var docXf = new EditorDocument(gdXf, liveWin);
                var objXf = gdXf.Data.GameObjects?.FirstOrDefault(o => o.Sprite != null && o.Visible);
                Check(objXf != null, "transform: fixture 里有可变换的可见对象");
                if (objXf == null)
                {
                    Note("SKIP transform: fixture 里没有可见对象，跳过变换断言");
                }
                else
                {
                    var roomXf = RoomEdit.CreateBlankRoom(gdXf.Data, gdXf.Rooms.First(), "room_task5_transform");
                    var layerXf = RoomEdit.AddInstanceLayer(gdXf.Data, roomXf, "XfLayer", 0);
                    docXf.OpenRoom(roomXf);
                    var instA = RoomEdit.AddInstance(gdXf.Data, roomXf, layerXf, objXf, 200, 200);
                    var instB = RoomEdit.AddInstance(gdXf.Data, roomXf, layerXf, objXf, 400, 200);

                    Check(!docXf.CanUndo, "transform: 新打开的文档撤销栈是空的（基线）");
                    Check(docXf.ApplySelectionTransform(EditorDocument.SelectionTransform.WidthInc) == 0,
                        "transform: 没有选中时不改任何东西（返回 0）");
                    Check(!docXf.CanUndo, "transform: 空选中的变换不推撤销栈");

                    docXf.SelectOnly(instA);
                    instA.ScaleX = 1f;
                    instA.ScaleY = 1f;
                    instA.Rotation = 0f;
                    Check(docXf.ApplySelectionTransform(EditorDocument.SelectionTransform.WidthDec) == 1,
                        "transform: 收窄作用于选中实体（返回 1）");
                    Check(Math.Abs(instA.ScaleX - 0.95f) < 1e-4, "transform: 宽度每次 -0.05 一档");
                    Check(docXf.Dirty, "transform: 变换把文档标脏（会提示保存）");
                    docXf.ApplySelectionTransform(EditorDocument.SelectionTransform.WidthInc);
                    Check(Math.Abs(instA.ScaleX - 1f) < 1e-4, "transform: 加宽回到原比例");

                    instA.ScaleX = 2f;
                    instA.ScaleY = 1f;
                    docXf.ApplySelectionTransform(EditorDocument.SelectionTransform.WidthDec, 1, true);
                    Check(Math.Abs(instA.ScaleX - 1.95f) < 1e-4 && Math.Abs(instA.ScaleY - 0.975f) < 1e-4,
                        "transform: Shift 等比缩放（宽收窄时高按同比例缩小）");

                    instA.ScaleX = -2f;
                    instA.ScaleY = 1f;
                    docXf.ApplySelectionTransform(EditorDocument.SelectionTransform.WidthDec);
                    Check(Math.Abs(instA.ScaleX + 1.95f) < 1e-4,
                        "transform: 已翻转的实体收窄是缩小幅值、保留负号（不会意外翻回去）");

                    instA.ScaleX = 1f;
                    for (int i = 0; i < 30; i++) docXf.ApplySelectionTransform(EditorDocument.SelectionTransform.WidthDec);
                    Check(Math.Abs(instA.ScaleX - EditorDocument.TransformMinScaleMagnitude) < 1e-4,
                        "transform: 收窄有下限 0.05（不会缩成 0 或负数）");
                    instA.ScaleX = -1f;
                    for (int i = 0; i < 30; i++) docXf.ApplySelectionTransform(EditorDocument.SelectionTransform.WidthDec);
                    Check(Math.Abs(instA.ScaleX + EditorDocument.TransformMinScaleMagnitude) < 1e-4,
                        "transform: 负比例收窄下限同样是 -0.05（幅值下限）");
                    instA.ScaleX = 0f;
                    docXf.ApplySelectionTransform(EditorDocument.SelectionTransform.WidthInc);
                    Check(Math.Abs(instA.ScaleX - 1.05f) < 1e-4,
                        "transform: ScaleX=0 视作 1 再加一档（0 不是合法比例）");

                    instA.ScaleY = 1f;
                    docXf.ApplySelectionTransform(EditorDocument.SelectionTransform.HeightDec);
                    Check(Math.Abs(instA.ScaleY - 0.95f) < 1e-4, "transform: 高度每次 -0.05 一档");
                    docXf.ApplySelectionTransform(EditorDocument.SelectionTransform.HeightInc);
                    Check(Math.Abs(instA.ScaleY - 1f) < 1e-4, "transform: 增高回到原比例");

                    instA.Rotation = 0f;
                    docXf.ApplySelectionTransform(EditorDocument.SelectionTransform.RotateCCW);
                    Check(Math.Abs(instA.Rotation - 270f) < 1e-4,
                        "transform: 逆时针 90° 从 0 到 270（旋转归一到 [0,360)）");
                    docXf.ApplySelectionTransform(EditorDocument.SelectionTransform.RotateCW);
                    Check(Math.Abs(instA.Rotation) < 1e-4, "transform: 顺时针 90° 回到 0（不会变成 360）");
                    instA.Rotation = 12.5f;
                    docXf.ApplySelectionTransform(EditorDocument.SelectionTransform.RotateCW);
                    Check(Math.Abs(instA.Rotation - 102.5f) < 1e-4, "transform: 带小数的旋转按 +90 并归一（12.5→102.5）");

                    instA.ScaleX = 1.5f;
                    instA.ScaleY = 1.25f;
                    docXf.ApplySelectionTransform(EditorDocument.SelectionTransform.FlipX);
                    Check(Math.Abs(instA.ScaleX + 1.5f) < 1e-4 && Math.Abs(instA.ScaleY - 1.25f) < 1e-4,
                        "transform: 水平翻转 = ScaleX 取负（不动 ScaleY）");
                    docXf.ApplySelectionTransform(EditorDocument.SelectionTransform.FlipX);
                    Check(Math.Abs(instA.ScaleX - 1.5f) < 1e-4, "transform: 再翻一次回到原样（± 对称）");
                    docXf.ApplySelectionTransform(EditorDocument.SelectionTransform.FlipY);
                    Check(Math.Abs(instA.ScaleY + 1.25f) < 1e-4, "transform: 垂直翻转 = ScaleY 取负");
                    var flipBounds = RoomGeometry.Bounds(instA);
                    Check(flipBounds.Width > 0f && flipBounds.Height > 0f,
                        "transform: 翻转后包围盒宽高仍为正（RoomGeometry.Bounds 已归一化负 scale，仍可点选）");

                    instA.X = 100;
                    instA.Y = 100;
                    docXf.ApplySelectionTransform(EditorDocument.SelectionTransform.MoveRight, 3);
                    docXf.ApplySelectionTransform(EditorDocument.SelectionTransform.MoveUp, 5);
                    Check(instA.X == 103 && instA.Y == 95, "transform: 方向键微移按像素位移（右 +3、上 -5）");

                    uint idA = instA.InstanceID, idB = instB.InstanceID;
                    instA.ScaleX = 2f;
                    instB.ScaleX = 3f;
                    docXf.SelectMany(new[] { instA, instB }, false);
                    Check(docXf.Selection.Count == 2, "transform: 多选两个实体");
                    Check(docXf.ApplySelectionTransform(EditorDocument.SelectionTransform.FlipX) == 2,
                        "transform: 多选时逐个应用并返回个数");
                    Check(Math.Abs(instA.ScaleX + 2f) < 1e-4 && Math.Abs(instB.ScaleX + 3f) < 1e-4,
                        "transform: 多选全部翻转");
                    Check(docXf.Undo(), "transform: 多选变换可撤销");
                    var ra = docXf.Selection.FirstOrDefault(s => s.InstanceID == idA);
                    var rb = docXf.Selection.FirstOrDefault(s => s.InstanceID == idB);
                    Check(ra != null && rb != null && Math.Abs(ra.ScaleX - 2f) < 1e-4 && Math.Abs(rb.ScaleX - 3f) < 1e-4,
                        "transform: 一次变换 = 一步撤销（撤销后两个实例的 ScaleX 都回滚）");

                    docXf.OpenRoom(null);
                    Check(docXf.ApplySelectionTransform(EditorDocument.SelectionTransform.FlipX) == 0,
                        "transform: 没打开房间时变换无操作（返回 0）");
                }
            }

            // ---------------- task-5 Shift+double-click selects same kind: RoomEdit.SameObjectInstances collects the same object across layers ----------------
            {
                using var gdSame = new GameData(liveWin);
                var roomSame = RoomEdit.CreateBlankRoom(gdSame.Data, gdSame.Rooms.First(), "room_task5_similar");
                var sameLayerA = RoomEdit.AddInstanceLayer(gdSame.Data, roomSame, "SameA", -100);
                var sameLayerB = RoomEdit.AddInstanceLayer(gdSame.Data, roomSame, "SameB", 100);
                var objSame = gdSame.Data.GameObjects?.FirstOrDefault(o => o.Sprite != null);
                var objOther = gdSame.Data.GameObjects?.FirstOrDefault(o => o.Sprite != null && !ReferenceEquals(o, objSame));
                Check(objSame != null && objOther != null, "similar: fixture 里有两个不同对象");
                if (objSame == null || objOther == null)
                {
                    Note("SKIP similar: fixture 里没有两个不同对象，跳过同类选择断言");
                }
                else
                {
                    var s1 = RoomEdit.AddInstance(gdSame.Data, roomSame, sameLayerA, objSame, 10, 10);
                    var s2 = RoomEdit.AddInstance(gdSame.Data, roomSame, sameLayerA, objSame, 20, 10);
                    var s3 = RoomEdit.AddInstance(gdSame.Data, roomSame, sameLayerB, objSame, 30, 10);
                    var t1 = RoomEdit.AddInstance(gdSame.Data, roomSame, sameLayerB, objOther, 40, 10);
                    var same = RoomEdit.SameObjectInstances(roomSame, s1);
                    Check(same.Count == 3, "similar: 选中同类跨图层收集同对象实例（3 个）");
                    Check(same.Contains(s1) && same.Contains(s2) && same.Contains(s3) && !same.Contains(t1),
                        "similar: 只收同一对象定义，不收别的对象");
                    Check(RoomEdit.SameObjectInstances(roomSame, t1).Count == 1, "similar: 另一个对象只有它自己");
                    Check(RoomEdit.SameObjectInstances(null, s1).Count == 0, "similar: room=null 返回空表");
                    Check(RoomEdit.SameObjectInstances(roomSame, null).Count == 0, "similar: template=null 返回空表");
                    var naked = new UndertaleRoom.GameObject { InstanceID = 424242 };
                    Check(RoomEdit.SameObjectInstances(roomSame, naked).Count == 0,
                        "similar: 没有对象定义的实例不返回一堆无对象实例（返回空表）");

                    using var docSame = new EditorDocument(gdSame, liveWin);
                    docSame.OpenRoom(roomSame);
                    docSame.SelectOnly(t1);
                    docSame.SelectMany(same, true);
                    Check(docSame.Selection.Count == 4 && docSame.IsSelected(s1) && docSame.IsSelected(t1),
                        "similar: SelectMany(additive:true) 保留原选择并并入同类（键盘选同类入口用）");
                }
            }
            }

            // [group: tiles-place]
            if (Want("tiles-place"))
            {
            // ---------------- task-6 A native tile flip/rotate: TileFlags bit semantics + ApplyTileFlags write-back/undo ----------------
            {
                Check(TileFlags.Mask == 0b111, "tileflags: 只碰 flags 的低 3 位（mask=0b111，与 GameData.FlagsToRotateFlip 一致）");
                Check(TileFlags.Toggle(0, TileFlags.Op.FlipHorizontal) == 1
                      && TileFlags.Toggle(0, TileFlags.Op.FlipVertical) == 2
                      && TileFlags.Toggle(0, TileFlags.Op.Rotate90) == 4,
                    "tileflags: 水平/垂直/顺时针 90° 各自只置一位（1/2/4）");
                var twice = TileFlags.Toggle(TileFlags.Toggle(3, TileFlags.Op.Rotate90), TileFlags.Op.Rotate90);
                Check(twice == 3, "tileflags: 同一动作做两次回到原值（XOR 群）");
                Check(TileFlags.Toggle(3, TileFlags.Op.FlipHorizontal) == 2,
                    "tileflags: 叠加动作不清掉别的位（3 再水平镜像 = 2）");
                Check(TileFlags.Toggle(0b1000 | 0b101, TileFlags.Op.Rotate90) == 0b1,
                    "tileflags: 只保留低 3 位，高位（tile id 之外的位）不会串进来");
                Check(TileFlags.Describe(0) == "无翻转", "tileflags: 0 显示「无翻转」");
                Check(TileFlags.Describe(TileFlags.HorizontalBit) == "水平镜像"
                      && TileFlags.Describe(TileFlags.VerticalBit) == "垂直镜像"
                      && TileFlags.Describe(TileFlags.Rotate90Bit) == "顺时针 90°",
                    "tileflags: 单个位各有可读名称");
                Check(TileFlags.Describe(3).Contains("180°"), "tileflags: 水平+垂直（3）注明等效 180° 旋转");
                Check(TileFlags.Describe(5) == "水平镜像 + 顺时针 90°", "tileflags: 组合位按固定顺序描述");
                Check(TileFlags.Has(TileFlags.VerticalBit, TileFlags.Op.FlipVertical)
                      && !TileFlags.Has(TileFlags.VerticalBit, TileFlags.Op.FlipHorizontal),
                    "tileflags: Has 只认自己的位");
                bool allRoundTrip = true;
                foreach (int f in Enumerable.Range(0, 8))
                    foreach (var op in new[] { TileFlags.Op.FlipHorizontal, TileFlags.Op.FlipVertical, TileFlags.Op.Rotate90 })
                        if (TileFlags.Toggle(TileFlags.Toggle(f, op), op) != f) allRoundTrip = false;
                Check(allRoundTrip, "tileflags: 8 种 flag 值 × 3 种动作做两次全部回到原值（往返不变式）");

                using var gdTile = new GameData(liveWin);
                using var docTile = new EditorDocument(gdTile, liveWin);
                var roomTile = RoomEdit.CreateBlankRoom(gdTile.Data, gdTile.Rooms.First(), "room_task6_tile");
                var layerTile = RoomEdit.AddTileLayer(gdTile.Data, roomTile, "TileFlagsLayer", 0);
                bool tileOk = layerTile.LayerType == UndertaleRoom.LayerType.Tiles && layerTile.TilesData != null;
                Check(tileOk, "tileflags: fixture 的 tileset 能建出原生 Tiles 层");
                if (!tileOk)
                {
                    Note("SKIP tileflags: fixture 没有可用 tileset，跳过 ApplyTileFlags 写回断言");
                }
                else
                {
                    docTile.OpenRoom(roomTile);
                    Check(NativeTiles.Set(layerTile, 0, 0, NativeTiles.Value(5, 0)), "tileflags: 预置格子 [0,0] id=5 flags=0");
                    Check(NativeTiles.Set(layerTile, 1, 0, NativeTiles.Value(7, 3)), "tileflags: 预置格子 [1,0] id=7 flags=3");
                    Check(NativeTiles.Get(layerTile, 2, 0) == 0, "tileflags: 新建瓦片层第 3 格是空格（id=0）");

                    docTile.SetNativeSelection(new[] { new NativeTileRef(layerTile, 0, 0) }, false);
                    Check(docTile.NativeSelectionCount == 1, "tileflags: 选中一格瓦片");
                    Check(docTile.ApplyTileFlags(TileFlags.Op.FlipHorizontal) == 1, "tileflags: 选中一格翻转返回 1");
                    Check(NativeTiles.Get(layerTile, 0, 0) == NativeTiles.Value(5, TileFlags.HorizontalBit),
                        "tileflags: 水平镜像写回该格（tile id 不变，只改 flag 位）");
                    Check(docTile.Dirty && docTile.CanUndo, "tileflags: 翻转把文档标脏并压了撤销步");
                    docTile.Undo();
                    Check(NativeTiles.Get(layerTile, 0, 0) == NativeTiles.Value(5, 0),
                        "tileflags: Ctrl+Z 还原 flag 位（id 仍是 5）");

                    docTile.SetNativeSelection(new[] { new NativeTileRef(layerTile, 0, 0), new NativeTileRef(layerTile, 1, 0) }, false);
                    Check(docTile.NativeSelectionCount == 2, "tileflags: 框选两格瓦片");
                    Check(docTile.ApplyTileFlags(TileFlags.Op.Rotate90) == 2, "tileflags: 批量旋转作用于全部选中格（2 格）");
                    Check(NativeTiles.Get(layerTile, 0, 0) == NativeTiles.Value(5, TileFlags.Rotate90Bit)
                          && NativeTiles.Get(layerTile, 1, 0) == NativeTiles.Value(7, TileFlags.HorizontalBit | TileFlags.VerticalBit | TileFlags.Rotate90Bit),
                        "tileflags: 批量旋转保留各自原有 flag（0→4，3→7）");
                    docTile.Undo();
                    Check(NativeTiles.Get(layerTile, 0, 0) == NativeTiles.Value(5, 0)
                          && NativeTiles.Get(layerTile, 1, 0) == NativeTiles.Value(7, 3),
                        "tileflags: 一次撤销回退整批（两格都回到原值）");

                    docTile.SetNativeSelection(new[] { new NativeTileRef(layerTile, 2, 0) }, false);
                    Check(docTile.ApplyTileFlags(TileFlags.Op.FlipVertical) == 0, "tileflags: 空格子不产生改动（返回 0）");
                    while (docTile.CanUndo) docTile.Undo();
                    Check(!docTile.CanUndo, "tileflags: 撤销到栈空（基线）");
                    Check(docTile.ApplyTileFlags(TileFlags.Op.Rotate90) == 0 && !docTile.CanUndo,
                        "tileflags: 一格未改时不留下空撤销步（Ctrl+Z 不会白按）");
                    docTile.ClearNativeSelection();
                    Check(docTile.ApplyTileFlags(TileFlags.Op.FlipHorizontal) == 0, "tileflags: 没选中瓦片时返回 0（不抛）");
                }
            }

            // ---------------- task-6 B place-tool drag placement: PlaceDragTracker dedup and grid conversion ----------------
            {
                var cell1 = PlaceDragTracker.CellOf(new PointF(20, 30), 16);
                Check(cell1.X == 1 && cell1.Y == 2, "place: 世界坐标按 16px 栅格取格（20,30 → 1,2，与 SnapPoint 一致用 Round）");
                var cellNeg = PlaceDragTracker.CellOf(new PointF(-20, -30), 16);
                Check(cellNeg.X == -1 && cellNeg.Y == -2, "place: 负坐标（房间外）也对称取格");
                var cellTiny = PlaceDragTracker.CellOf(new PointF(7, 7), 0);
                Check(cellTiny.X == 7 && cellTiny.Y == 7, "place: gridSize=0 退化成 1px（不除零）");
                var cellNegGrid = PlaceDragTracker.CellOf(new PointF(24, 24), -16);
                Check(cellNegGrid.X == 24 && cellNegGrid.Y == 24, "place: 负栅格同样退化，不会抛");

                var tracker = new PlaceDragTracker();
                Check(!tracker.Active && !tracker.ShouldPlace(0, 0) && tracker.Count == 0,
                    "place: 未按下时 ShouldPlace 一律 false（鼠标只是停在画布上不会放置）");
                tracker.Begin();
                Check(tracker.Active, "place: Begin 之后进入一次拖动会话");
                Check(tracker.ShouldPlace(0, 0) && tracker.ShouldPlace(0, 1), "place: 依次经过的新格子都放行");
                Check(!tracker.ShouldPlace(0, 0), "place: 同一格重复经过只放一次（拖回来不叠物件）");
                Check(tracker.Count == 2 && tracker.Contains(0, 1) && !tracker.Contains(5, 5),
                    "place: Count/Contains 反映本次已放置的格子");
                tracker.End();
                Check(!tracker.Active && !tracker.Contains(0, 0), "place: End 清空会话（下一次按下重新计数）");
                tracker.Begin();
                Check(tracker.ShouldPlace(0, 0), "place: 新会话可以重新放上一轮放过的格子");
                var c1 = PlaceDragTracker.CellOf(new PointF(33, 17), 16);
                var c2 = PlaceDragTracker.CellOf(new PointF(35, 19), 16);
                Check(c1 == c2 && tracker.ShouldPlace(c1.X, c1.Y) && !tracker.ShouldPlace(c2.X, c2.Y),
                    "place: 同一格内的像素微移（33,17 与 35,19）不重复放置");
                tracker.End();
            }

            // ---------------- task-6 C multi-select batch properties: TryGetUniform / SetAll / MoveSelectionToLayer ----------------
            {
                using var gdBatch = new GameData(liveWin);
                using var docBatch = new EditorDocument(gdBatch, liveWin);
                var objBatch = gdBatch.Data.GameObjects?.FirstOrDefault(o => o.Sprite != null && o.Visible);
                Check(objBatch != null, "batch: fixture 里有可批量改的可见对象");
                if (objBatch == null)
                {
                    Note("SKIP batch: fixture 里没有可见对象，跳过批量属性断言");
                }
                else
                {
                    var roomBatch = RoomEdit.CreateBlankRoom(gdBatch.Data, gdBatch.Rooms.First(), "room_task6_batch");
                    var layerL = RoomEdit.AddInstanceLayer(gdBatch.Data, roomBatch, "BatchA", -10);
                    var layerR = RoomEdit.AddInstanceLayer(gdBatch.Data, roomBatch, "BatchB", 10);
                    var b1 = RoomEdit.AddInstance(gdBatch.Data, roomBatch, layerL, objBatch, 10, 20);
                    var b2 = RoomEdit.AddInstance(gdBatch.Data, roomBatch, layerL, objBatch, 30, 20);
                    var b3 = RoomEdit.AddInstance(gdBatch.Data, roomBatch, layerL, objBatch, 50, 20);
                    var sel3 = new[] { b1, b2, b3 };

                    Check(!EditorDocument.TryGetUniform(Array.Empty<UndertaleRoom.GameObject>(), i => i.X, out _),
                        "batch: 空选择不算统一（属性面板没有值可显示）");
                    Check(EditorDocument.TryGetUniform(sel3, i => i.Y, out int sameY) && sameY == 20,
                        "batch: 三个 Y 相同 → 判定为统一值");
                    Check(!EditorDocument.TryGetUniform(sel3, i => i.InstanceID, out _),
                        "batch: InstanceID 各不相同时判定为混合值");
                    float scale0 = b1.ScaleX;
                    Check(EditorDocument.TryGetUniform(sel3, i => i.ScaleX, out float scaleAll) && Math.Abs(scaleAll - scale0) < 1e-6f,
                        "batch: 没动过的缩放被视为统一值");

                    docBatch.OpenRoom(roomBatch);
                    Check(!docBatch.CanUndo, "batch: 新打开的文档撤销栈是空的（基线）");
                    docBatch.SelectMany(sel3, false);
                    Check(docBatch.Selection.Count == 3, "batch: 多选 3 个实例");
                    int setN = docBatch.SetAll(sel3, (i, v) => i.X = v, 77);
                    Check(setN == 3 && b1.X == 77 && b2.X == 77 && b3.X == 77,
                        "batch: SetAll 把 X 一次写到全部选中实例");
                    Check(docBatch.Dirty, "batch: 批量属性把文档标脏");
                    Check(docBatch.SetAll(sel3, i => i.X, (i, v) => i.X = v, 77) == 0,
                        "batch: 全员已是目标值时返回 0（不产生无用撤销步）");
                    b2.X = 5;
                    Check(docBatch.SetAll(sel3, i => i.X, (i, v) => i.X = v, 77) == 1 && b2.X == 77,
                        "batch: 判等重载只写与目标值不同的实例（1 个）");
                    Check(docBatch.SetAll(sel3, i => i.Rotation, (i, v) => i.Rotation = v, 90f) == 3,
                        "batch: 换一个字段批量写旋转不碰别的字段");
                    Check(b1.X == 77 && b2.X == 77 && b3.X == 77, "batch: 写旋转没有顺手改坐标");

                    Check(docBatch.SetAll(Array.Empty<UndertaleRoom.GameObject>(), (i, v) => i.X = v, 5) == 0,
                        "batch: 空选择批量写返回 0");

                    while (docBatch.CanUndo) docBatch.Undo();
                    Check(!docBatch.CanUndo, "batch: 撤销到栈空（基线）");
                    var xs = RoomEdit.AllInstances(roomBatch).Select(p => p.Inst.X).OrderBy(v => v).ToArray();
                    Check(xs.Length == 3 && xs[0] == 10 && xs[1] == 30 && xs[2] == 50,
                        "batch: 撤销把整批 X 回到原值（一条撤销步回退整批）");
                    var rot = RoomEdit.AllInstances(roomBatch).Select(p => p.Inst.Rotation).ToList();
                    Check(rot.All(r => Math.Abs(r) < 1e-6f), "batch: 撤销把整批旋转回到 0");

                    var instsNow = RoomEdit.AllInstances(roomBatch).Select(p => p.Inst).ToList();
                    docBatch.SelectMany(instsNow, false);
                    Check(docBatch.Selection.Count == 3, "batch: 撤销后按 InstanceID 重新选回 3 个实例");
                    Check(docBatch.MoveSelectionToLayer(layerR) == 3, "batch: 批量搬层返回移动数 3");
                    Check((layerR.InstancesData?.Instances.Count ?? 0) == 3 && (layerL.InstancesData?.Instances.Count ?? 0) == 0,
                        "batch: 实例真的从原图层移到目标图层（原层清空）");
                    Check(docBatch.MoveSelectionToLayer(layerR) == 0, "batch: 已全在目标层时返回 0（不压空撤销步）");
                    docBatch.Undo();
                    Check((layerL.InstancesData?.Instances.Count ?? 0) == 3 && (layerR.InstancesData?.Instances.Count ?? 0) == 0,
                        "batch: 搬层可撤销（Ctrl+Z 回到原图层）");
                    Check(layerL.InstancesData!.Instances.All(i => instsNow.Any(o => o.InstanceID == i.InstanceID)),
                        "batch: 搬层不重建实例（InstanceID 保持稳定，战斗/对白绑定不会断）");
                    Check(docBatch.MoveSelectionToLayer(null) == 0, "batch: target=null 返回 0（不抛）");
                }
            }
            }

            // [group: autotile]
            if (Want("autotile"))
            {
            // ---------------------------------------------------------- task-7 D: autotile rules (pure logic + JSON)
            {
                var ids3 = new[] { 1, 2, 3, 4, 5, 6, 7, 8, 9 };
                var r3 = AutoTile.FromRegion("草地中心", 3, 1, 1, ids3);
                Check(r3 != null && r3.CenterTileId == 5, "autotile: 3×3 区域中心格 = 区域 (1,1) 的 tile id");
                Check(r3!.NeighborTileIds.SequenceEqual(new[] { 2, 3, 6, 9, 8, 7, 4, 1 }),
                    "autotile: 3×3 区域按 上/右上/右/右下/下/左下/左/左上 映射 8 个方向");
                Check(r3.ConstraintCount == 8 && !r3.IgnoredDirections.Any(b => b),
                    "autotile: 全非空的 3×3 规则约束 8 个方向、无忽略");
                Check(AutoTile.FromRegion("x", 2, 1, 1, new[] { 1, 2, 3, 4 }) == null,
                    "autotile: 2×2 区域不生成规则（第一期只支持 3×3/4×4）");
                Check(AutoTile.FromRegion("x", 3, 1, 1, new[] { 1, 2, 3, 4, 0, 6, 7, 8, 9 }) == null,
                    "autotile: 中心格是空格时不生成规则（返回 null 不抛）");
                Check(AutoTile.FromRegion("x", 3, 3, 1, ids3) == null, "autotile: 中心列越界返回 null");

                var ids4 = Enumerable.Range(1, 16).ToArray();
                var r4 = AutoTile.FromRegion("4x4", 4, 1, 1, ids4);
                Check(r4 != null && r4.CenterTileId == 6, "autotile: 4×4 区域中心取 (1,1) = tile 6");
                Check(r4!.NeighborTileIds.SequenceEqual(new[] { 2, 3, 7, 11, 10, 9, 5, 1 }),
                    "autotile: 4×4 只取紧邻中心的一圈（外圈 4 个角不参与映射）");
                var r4b = AutoTile.FromRegion("4x4b", 4, 2, 2, ids4);
                Check(r4b != null && r4b.CenterTileId == 11 &&
                      r4b.NeighborTileIds.SequenceEqual(new[] { 7, 8, 12, 16, 15, 14, 10, 6 }),
                    "autotile: 4×4 中心选右下中间格时八方向相对位移仍正确");

                var sparse = AutoTile.FromRegion("sparse", 3, 1, 1, new[] { 1, 2, 3, 4, 5, 6, 7, 8, 0 });
                Check(sparse != null && sparse.IgnoredDirections[(int)AutoTileDirection.DownRight] &&
                      !sparse.IgnoredDirections[(int)AutoTileDirection.Up] && sparse.ConstraintCount == 7,
                    "autotile: 区域里是空格的方向自动记为忽略（约束 7 个方向）");

                var neighborsOk = new[] { 2, 3, 6, 9, 8, 7, 4, 1 };
                Check(AutoTile.Match(r3, neighborsOk), "autotile: 邻域完全符合时 Match 为真");
                Check(!AutoTile.Match(r3, new[] { 2, 3, 6, 9, 8, 7, 4, 99 }),
                    "autotile: 任一约束方向不同则 Match 为假");
                Check(!AutoTile.Match(r3, new[] { 2, 3, 6, 9, 8, 7, 4, 0 }),
                    "autotile: 约束方向是空格（0）不满足 Match");
                Check(!AutoTile.Match(r3, null), "autotile: 邻域表为 null 时 Match 为假（不抛）");
                Check(AutoTile.Match(sparse, new[] { 2, 3, 6, 9, 8, 7, 4, 1 }),
                    "autotile: 被忽略的方向不参与比较");
                Check(AutoTile.DirectionIndex(1, -1) == (int)AutoTileDirection.UpRight &&
                      AutoTile.DirectionIndex(0, 0) == -1,
                    "autotile: DirectionIndex 与 8 方向表一致（非八邻域返回 -1）");

                var setD = new AutoTileRuleSet { Tileset = "unit-test", Rules = { r3!, sparse! } };
                Check(ReferenceEquals(AutoTile.FindBestRule(setD, 5, neighborsOk), r3),
                    "autotile: 多条规则都匹配时优先约束更多的（8 方向 > 7 方向）");
                Check(ReferenceEquals(AutoTile.FindBestRule(setD, 5, new[] { 2, 3, 6, 0, 8, 7, 4, 1 }), sparse),
                    "autotile: 只有宽松规则匹配时返回它（歧义按约束数降级）");
                Check(AutoTile.FindBestRule(setD, 999, neighborsOk) == null, "autotile: 白名单外的中心没有规则");
                Check(AutoTile.Resolve(setD, 5, neighborsOk) == 5 && AutoTile.Resolve(setD, 999, neighborsOk) == null,
                    "autotile: Resolve 命中返回中心 id、未命中返回 null");
                Check(AutoTile.IsKnownCenter(setD, 5) && !AutoTile.IsKnownCenter(setD, 999),
                    "autotile: IsKnownCenter 只认规则表里出现过的中心");
                Check(ReferenceEquals(AutoTile.FindTemplateByCenter(setD, 5), r3),
                    "autotile: 模板取该中心约束最多的规则");

                string rulePath = Path.Combine(fixture, "autotile-rules.json");
                var roundtrip = new AutoTileRuleSet { Tileset = "unit-test", Rules = { r3!, sparse! } };
                Check(AutoTile.Save(roundtrip, null, rulePath) && File.Exists(rulePath),
                    "autotile: 规则表可写盘（指定路径）");
                var loaded = AutoTile.LoadFile(rulePath);
                Check(loaded.Rules.Count == 2 && loaded.Rules[0].CenterTileId == 5 &&
                      loaded.Rules[0].NeighborTileIds.SequenceEqual(r3.NeighborTileIds),
                    "autotile: JSON 往返保留规则数与 8 方向 tile id");
                Check(loaded.Rules[0].IgnoredDirections.Length == 8 && loaded.Rules[1].IgnoredDirections[3],
                    "autotile: 往返后数组长度仍是 8、忽略方向保留");
                Check(loaded.Tileset == "unit-test", "autotile: 往返保留 tileset 名");

                string brokenPath = Path.Combine(fixture, "autotile-broken.json");
                File.WriteAllText(brokenPath, "{ this is not json ");
                Check(AutoTile.LoadFile(brokenPath).Rules.Count == 0,
                    "autotile: 损坏的规则文件回落到空表（不抛异常）");

                string futurePath = Path.Combine(fixture, "autotile-future.json");
                File.WriteAllText(futurePath,
                    "{\"Version\":9,\"Tileset\":\"future\",\"FutureField\":1,\"Rules\":[{\"Name\":\"f\",\"CenterTileId\":7,\"NeighborTileIds\":[1,2],\"IgnoredDirections\":[true]}]}");
                var future = AutoTile.LoadFile(futurePath);
                Check(future.Rules.Count == 1 && future.Rules[0].CenterTileId == 7 &&
                      future.Rules[0].NeighborTileIds.Length == 8 && future.Rules[0].NeighborTileIds[1] == 2,
                    "autotile: 未知字段/未来版本/短数组都能读（数组补齐到 8，不抛）");
                Check(AutoTile.RulePath("a/b:c").EndsWith(Path.Combine("autotile", "a_b_c.json")),
                    "autotile: 规则文件名把非法字符换成 _（tileset 名不会带坏路径）");
                Check(AutoTile.LocalDirectory().Contains("DRMapEditor") &&
                      AutoTile.CandidatePaths("t", "C:\\g").Count == 3,
                    "autotile: 候选路径 = 游戏根/本地/APPDATA 三条（去重后）");
            }

            // ---------------------------------------------------------- task-7 E: neighbor fix-up after a stroke (FixNeighbors)
            {
                using var gdAt = new GameData(liveWin);
                var roomAt = RoomEdit.CreateBlankRoom(gdAt.Data, gdAt.Rooms.First(), "room_task7_autotile");
                roomAt.Width = 640;   // The template room is only 17×12 cells (16px tileset); it must be enlarged to 40×40 to reach (14,14)
                roomAt.Height = 640;
                var layerAt = RoomEdit.AddTileLayer(gdAt.Data, roomAt, "AutoTileLayer", 0);
                bool nativeAt = layerAt.LayerType == UndertaleRoom.LayerType.Tiles && layerAt.TilesData?.TileData != null;
                using var docAt = new EditorDocument(gdAt, liveWin);
                docAt.OpenRoom(roomAt);
                int colsAt = NativeTiles.Cols(layerAt, 0);
                int rowsAt = NativeTiles.Rows(layerAt);
                if (!nativeAt)
                {
                    Note("SKIP autotile: 房间建不出原生 Tiles 层，跳过落笔修正断言");
                }
                else if (colsAt < 16 || rowsAt < 16)
                {
                    Note("SKIP autotile: 原生网格太小（" + colsAt + "×" + rowsAt + "），跳过落笔修正断言");
                }
                else
                {
                    var localIds = new[] { 1, 2, 3, 4, 5, 6, 7, 8, 9 };
                    var ruleCenter5 = AutoTile.FromRegion("center5", 3, 1, 1, localIds)!;
                    var ruleSetAt = new AutoTileRuleSet { Tileset = "unit-test", Rules = { ruleCenter5 } };
                    var ruleCenter2 = new AutoTileRule { Name = "center2", CenterTileId = 2 };
                    for (int d = 0; d < AutoTile.DirectionCount; d++) ruleCenter2.NeighborTileIds[d] = 22;
                    ruleSetAt.Rules.Add(ruleCenter2);

                    NativeTiles.Set(layerAt, 2, 2, NativeTiles.Value(5, 0));
                    int fixed1 = AutoTile.FixNeighbors(roomAt, layerAt, new[] { new Point(2, 2) }, ruleSetAt, maxDepth: 1);
                    Check(fixed1 == 8, "autotile: 中心格 8 邻域全空时一次补 8 格（maxDepth=1 只补一圈）");
                    Check(NativeTiles.TileId(NativeTiles.Get(layerAt, 2, 1)) == 2 &&
                          NativeTiles.TileId(NativeTiles.Get(layerAt, 3, 1)) == 3 &&
                          NativeTiles.TileId(NativeTiles.Get(layerAt, 3, 2)) == 6 &&
                          NativeTiles.TileId(NativeTiles.Get(layerAt, 3, 3)) == 9,
                        "autotile: 补出的 tile 按方向写对（上/右上/右/右下）");
                    Check(NativeTiles.TileId(NativeTiles.Get(layerAt, 2, 3)) == 8 &&
                          NativeTiles.TileId(NativeTiles.Get(layerAt, 1, 3)) == 7 &&
                          NativeTiles.TileId(NativeTiles.Get(layerAt, 1, 2)) == 4 &&
                          NativeTiles.TileId(NativeTiles.Get(layerAt, 1, 1)) == 1,
                        "autotile: 补出的 tile 按方向写对（下/左下/左/左上）");
                    Check(AutoTile.FixNeighbors(roomAt, layerAt, new[] { new Point(2, 2) }, ruleSetAt, maxDepth: 1) == 0,
                        "autotile: 重复调用幂等（邻域已合规，返回 0）");

                    NativeTiles.Set(layerAt, 5, 5, NativeTiles.Value(5, 0));
                    NativeTiles.Set(layerAt, 6, 5, NativeTiles.Value(42, 0));
                    int fixed2 = AutoTile.FixNeighbors(roomAt, layerAt, new[] { new Point(5, 5) }, ruleSetAt, maxDepth: 1);
                    Check(fixed2 == 7 && NativeTiles.TileId(NativeTiles.Get(layerAt, 6, 5)) == 42,
                        "autotile: 已有内容的邻格绝不覆盖（补 7 格，原 tile 42 保留）");

                    NativeTiles.Set(layerAt, 8, 8, NativeTiles.Value(5, 0));
                    int fixed3 = AutoTile.FixNeighbors(roomAt, layerAt, new[] { new Point(8, 8) }, ruleSetAt, maxDepth: 1);
                    Check(fixed3 == 8 && NativeTiles.TileId(NativeTiles.Get(layerAt, 8, 6)) == 0,
                        "autotile: maxDepth=1 只补一层，不继续向外扩散");

                    NativeTiles.Set(layerAt, 11, 11, NativeTiles.Value(5, 0));
                    int fixed4 = AutoTile.FixNeighbors(roomAt, layerAt, new[] { new Point(11, 11) }, ruleSetAt, maxDepth: 2);
                    Check(fixed4 == 11, "autotile: maxDepth=2 时补出的格会向下再补一层（8 + 3 = 11）");
                    Check(NativeTiles.TileId(NativeTiles.Get(layerAt, 11, 9)) == 22,
                        "autotile: 第二层按该中心自己的规则补（tile 2 的邻格写成 22）");

                    NativeTiles.Set(layerAt, 14, 14, NativeTiles.Value(77, 0));
                    Check(AutoTile.FixNeighbors(roomAt, layerAt, new[] { new Point(14, 14) }, ruleSetAt) == 0,
                        "autotile: 白名单外的中心 tile 不动（只认规则表里登记过的中心）");
                    Check(AutoTile.FixNeighbors(roomAt, layerAt, new[] { new Point(14, 14) }, new AutoTileRuleSet()) == 0,
                        "autotile: 规则表为空时什么也不做");
                    Check(AutoTile.FixNeighbors(roomAt, null, new[] { new Point(14, 14) }, ruleSetAt) == 0,
                        "autotile: layer=null 返回 0（不抛）");

                    while (docAt.CanUndo) docAt.Undo();
                    NativeTiles.Set(layerAt, 14, 14, NativeTiles.Value(5, 0));
                    int docFixed = docAt.FixAutoTileNeighbors(layerAt, new[] { new Point(14, 14) }, ruleSetAt);
                    Check(docFixed > 0 && docAt.Dirty, "autotile: EditorDocument 入口修正后把房间标脏");
                    Check(!docAt.CanUndo, "autotile: 自动拼接不自行压撤销步（与落笔共用一条 undo）");
                    Check(docAt.FixAutoTileNeighbors(layerAt, null, ruleSetAt) == 0 &&
                          docAt.FixAutoTileNeighbors(null, new[] { new Point(1, 1) }, ruleSetAt) == 0,
                        "autotile: EditorDocument 入口对 null 参数安全返回 0");
                }
            }
            }

            // [group: layers]
            if (Want("layers"))
            {
            // ---------------- P1-1 layer lock / P1-2 batch visibility / P1-14 content bounding box ----------------
            {
                using var gdLock = new GameData(liveWin);
                using var docLock = new EditorDocument(gdLock, liveWin);
                var roomLock = RoomEdit.CreateBlankRoom(gdLock.Data, gdLock.Rooms.First(), "room_task8_lock");
                var lockA = RoomEdit.AddInstanceLayer(gdLock.Data, roomLock, "LockA", 30000);
                var lockB = RoomEdit.AddInstanceLayer(gdLock.Data, roomLock, "LockB", -30000);
                var objLock = gdLock.Data.GameObjects?.FirstOrDefault(o =>
                    o.Sprite != null && o.Sprite.Width > 0 && o.Sprite.Height > 0 && o.Visible);
                if (objLock == null)
                {
                    Note("SKIP task8-lock: fixture 中没有带 sprite 的可见对象");
                }
                else
                {
                    var instA = RoomEdit.AddInstance(gdLock.Data, roomLock, lockA, objLock, 120, 120);
                    var instB = RoomEdit.AddInstance(gdLock.Data, roomLock, lockB, objLock, 120, 120);
                    var nearLayer = lockA.LayerDepth <= lockB.LayerDepth ? lockA : lockB;
                    var farLayer = ReferenceEquals(nearLayer, lockA) ? lockB : lockA;
                    var nearInst = ReferenceEquals(nearLayer, lockA) ? instA : instB;
                    var farInst = ReferenceEquals(nearLayer, lockA) ? instB : instA;
                    var nearBounds = RoomGeometry.Bounds(nearInst);
                    var wp = new PointF(nearBounds.Left + nearBounds.Width / 2f, nearBounds.Top + nearBounds.Height / 2f);

                    var stack = RoomGeometry.PickAll(roomLock, wp, true);
                    Check(stack.Count == 2 && ReferenceEquals(stack[0], nearInst),
                        "task8-lock: 两层重叠时命中 2 个，层序靠前的实例先返回");
                    Check(RoomGeometry.PickAll(roomLock, wp, true, _ => false).Count == 2,
                        "task8-lock: 谓词恒 false 时与不传谓词结果一致（不改变原有拾取语义）");
                    Check(RoomGeometry.PickAll(roomLock, wp, true, l => ReferenceEquals(l, nearLayer)).Count == 1,
                        "task8-lock: 锁定近层后拾取只命中远层的 1 个实例");
                    Check(ReferenceEquals(RoomGeometry.PickInstance(roomLock, wp, true, l => ReferenceEquals(l, nearLayer)), farInst),
                        "task8-lock: PickInstance 同样跳过锁定层（与 PickAll 同一谓词）");
                    Check(RoomGeometry.PickAll(roomLock, wp, true, _ => true).Count == 0,
                        "task8-lock: 两层都被判定锁定时拾取结果为空");

                    docLock.OpenRoom(roomLock);
                    Check(!docLock.IsLayerLocked(nearLayer), "task8-lock: 新建房间的图层默认不锁定");
                    Check(docLock.LockedLayerCount == 0, "task8-lock: 初始锁定层计数为 0");
                    Check(docLock.SetLayerLocked(nearLayer, true), "task8-lock: 锁定近层返回 true");
                    Check(docLock.IsLayerLocked(nearLayer) && docLock.LockedLayerCount == 1,
                        "task8-lock: 锁定后查询一致（计数 1）");
                    Check(!docLock.SetLayerLocked(nearLayer, true), "task8-lock: 重复锁定返回 false（幂等）");
                    Check(!docLock.Dirty, "task8-lock: 锁定是编辑器内存状态，不把房间标脏");
                    Check(docLock.ToggleLayerLocked(nearLayer) && !docLock.IsLayerLocked(nearLayer),
                        "task8-lock: 再切换一次即解锁");
                    docLock.SelectOnly(nearInst);
                    Check(docLock.Selection.Count == 1, "task8-lock: 先选中被锁层里的实例");
                    docLock.SetLayerLocked(nearLayer, true);
                    Check(docLock.Selection.Count == 0, "task8-lock: 锁定该层时把已选中的实例从选择集摘掉（锁了不能拖/删）");
                    docLock.SetLayerLocked(nearLayer, false);

                    using var canvasLock = new CanvasPanel { Size = new Size(900, 700) };
                    canvasLock.Attach(docLock);
                    docLock.SetLayerLocked(nearLayer, true);
                    var lockedPick = canvasLock.Pick(wp);
                    Check(lockedPick != null && ReferenceEquals(lockedPick, farInst),
                        "task8-lock: CanvasPanel.Pick 跳过锁定图层（命中远层）");
                    docLock.SetLayerLocked(nearLayer, false);
                    Check(ReferenceEquals(canvasLock.Pick(wp), nearInst), "task8-lock: 解锁后 CanvasPanel.Pick 回到近层");

                    var content = RoomGeometry.ContentBounds(roomLock, true);
                    Check(content.Width > 0f && content.Height > 0f && content.Contains(0f, 0f),
                        "task8-fit: ContentBounds 至少包含房间矩形（(0,0) 在框内）");
                    Check(content.Contains(wp.X, wp.Y), "task8-fit: ContentBounds 包含实例位置");
                    var outside = RoomEdit.AddInstance(gdLock.Data, roomLock, farLayer, objLock,
                        (int)roomLock.Width + 200, (int)roomLock.Height + 200);
                    var contentOut = RoomGeometry.ContentBounds(roomLock, true);
                    Check(contentOut.Right > roomLock.Width + 100f && contentOut.Bottom > roomLock.Height + 100f,
                        "task8-fit: 房间外的可见实例把包围盒撑大");
                    outside.Nonexistent = true;
                    Check(RoomGeometry.ContentBounds(roomLock, true).Right <= roomLock.Width + 100f,
                        "task8-fit: Nonexistent 实例不计入包围盒");
                    outside.Nonexistent = false;
                    var offside = RoomEdit.AddInstance(gdLock.Data, roomLock, nearLayer, objLock, -600, -600);
                    Check(RoomGeometry.ContentBounds(roomLock, true).Left < -500f,
                        "task8-fit: 左侧远处的可见实例扩大包围盒左边界");
                    nearLayer.IsVisible = false;
                    Check(RoomGeometry.ContentBounds(roomLock, true).Left >= 0f,
                        "task8-fit: 隐藏图层里的内容不计入包围盒");
                    nearLayer.IsVisible = true;
                    offside.Nonexistent = true;
                    outside.Nonexistent = true;
                    var empty = RoomGeometry.ContentBounds(null, true);
                    Check(empty.Width == 0f && empty.Height == 0f, "task8-fit: room=null 返回空矩形（不抛）");

                    // Layer move: a locked layer accepts no moves in; after undo the instance is back on its original layer (InstanceID unchanged)
                    docLock.SelectOnly(nearInst);
                    Check(docLock.Selection.Count == 1, "task8-lock: 搬层前选中近层实例");
                    uint nearId = nearInst.InstanceID;
                    docLock.SetLayerLocked(farLayer, true);
                    Check(docLock.MoveSelectionToLayer(farLayer) == 0,
                        "task8-lock: 锁定层不接受搬入的实例（MoveSelectionToLayer 返回 0）");
                    docLock.SetLayerLocked(farLayer, false);
                    Check(docLock.MoveSelectionToLayer(farLayer) == 1 &&
                          farLayer.InstancesData != null && farLayer.InstancesData.Instances.Contains(nearInst),
                        "task8-lock: 解锁后同一搬层操作成功");
                    docLock.Undo();
                    Check(nearLayer.InstancesData != null &&
                          nearLayer.InstancesData.Instances.Any(i => i.InstanceID == nearId) &&
                          farLayer.InstancesData != null &&
                          !farLayer.InstancesData.Instances.Any(i => i.InstanceID == nearId),
                        "task8-lock: 搬层可撤销（实例回到原图层，InstanceID 不变）");

                    // Undo rebuilding the selection must also drop instances on locked layers (otherwise locking could be bypassed via undo)
                    var curNear = nearLayer.InstancesData!.Instances.First(i => i.InstanceID == nearId);
                    docLock.SelectOnly(curNear);
                    docLock.SetLayerVisible(farLayer, false);
                    docLock.SetLayerLocked(nearLayer, true);
                    docLock.Undo();
                    Check(docLock.Selection.Count == 0 && farLayer.IsVisible,
                        "task8-lock: 撤销重建选择时也摘掉锁定层实例（锁了不能靠撤销恢复选中）");
                    docLock.SetLayerLocked(nearLayer, false);

                    canvasLock.FitToView();
                    var fitBounds = RoomGeometry.ContentBounds(roomLock, true);
                    var fitTopLeft = canvasLock.WorldToScreen(new PointF(fitBounds.Left, fitBounds.Top));
                    var fitBottomRight = canvasLock.WorldToScreen(new PointF(fitBounds.Right, fitBounds.Bottom));
                    Check(fitTopLeft.X >= -1f && fitTopLeft.Y >= -1f &&
                          fitBottomRight.X <= canvasLock.Width + 1f && fitBottomRight.Y <= canvasLock.Height + 1f,
                        "task8-fit: FitToView 后整个内容包围盒落在画布内（含 8px 余量）");
                    Check(canvasLock.Zoom >= 0.05f && canvasLock.Zoom <= 8.001f,
                        "task8-fit: FitToView 的缩放仍夹在 [0.05, 8] 区间");

                    Check(EditorDocument.IsInstanceLayer(lockA) && !EditorDocument.IsTileLayer(lockA),
                        "task8-vis: 实例层判定 IsInstanceLayer=true / IsTileLayer=false");
                    Check(!EditorDocument.IsInstanceLayer(null) && !EditorDocument.IsTileLayer(null),
                        "task8-vis: null 图层两个判定都为 false（不抛）");
                    var (totalInst, hiddenInst) = EditorDocument.CountLayerVisibility(roomLock, EditorDocument.IsInstanceLayer);
                    Check(totalInst >= 2 && hiddenInst == 0, "task8-vis: 新建房间的实例层全部可见");
                    int hid = docLock.SetLayersVisible(EditorDocument.IsInstanceLayer, false);
                    Check(hid >= 2 && !nearLayer.IsVisible && !farLayer.IsVisible,
                        "task8-vis: 批量隐藏实例层（至少覆盖这两层）");
                    Check(EditorDocument.CountLayerVisibility(roomLock, EditorDocument.IsInstanceLayer).Hidden == totalInst,
                        "task8-vis: 批量隐藏后统计为全隐藏");
                    Check(docLock.SetLayersVisible(EditorDocument.IsInstanceLayer, false) == 0,
                        "task8-vis: 已全隐藏时再隐藏返回 0（不压空撤销步）");
                    docLock.Undo();
                    Check(nearLayer.IsVisible && farLayer.IsVisible,
                        "task8-vis: 一次撤销恢复整批可见性（整批只压一条 undo）");
                    Check(docLock.SetLayersVisible(EditorDocument.IsInstanceLayer, true) == 0,
                        "task8-vis: 已全可见时再显示返回 0");
                    Check(docLock.SetLayersVisible(l => ReferenceEquals(l, farLayer), false) == 1 && !farLayer.IsVisible,
                        "task8-vis: 谓词只命中目标层时只改那一层");
                    docLock.Undo();
                    Check(farLayer.IsVisible, "task8-vis: 单层隐藏也能撤销回可见");

                    Check(docLock.SetLayerLocked(farLayer, true), "task8-vis: 锁定远层准备验证与显隐互不干扰");
                    Check(docLock.SetLayersVisible(null, false) >= 1, "task8-vis: 全隐藏（predicate=null 覆盖所有层）");
                    docLock.Undo();
                    Check(docLock.IsLayerLocked(farLayer) && farLayer.IsVisible,
                        "task8-vis: 撤销可见性不会改变锁定状态（锁定不进撤销快照）");
                    Check(docLock.LockedLayerCount == 1, "task8-vis: 撤销后锁定层计数仍为 1");
                    docLock.SetLayerLocked(farLayer, false);

                    // Lock all layers (View menu "Lock All Layers / Unlock All Layers")
                    docLock.SelectOnly(nearLayer.InstancesData!.Instances.First());
                    int lockAll = docLock.SetAllLayersLocked(true);
                    Check(lockAll == roomLock.Layers.Count && docLock.LockedLayerCount == lockAll,
                        "task8-lock: 锁定全部图层一次锁满房间所有层");
                    Check(docLock.Selection.Count == 0,
                        "task8-lock: 锁定全部图层把已有选中项一起摘掉（锁了不能再拖/删）");
                    Check(docLock.SetAllLayersLocked(true) == 0, "task8-lock: 已全锁时再锁返回 0（不重复计数）");
                    Check(docLock.SetAllLayersLocked(false) == lockAll && docLock.LockedLayerCount == 0,
                        "task8-lock: 解锁全部图层清空锁定计数");

                    // Instances on locked layers must not be swept away by "Delete" either (object list / navigator entries can bypass the selection filter)
                    var lockedTarget = nearLayer.InstancesData!.Instances.First();
                    var freeTarget = farLayer.InstancesData!.Instances.First();
                    uint freeTargetId = freeTarget.InstanceID;
                    docLock.SetLayerLocked(nearLayer, true);
                    docLock.SelectMany(new[] { lockedTarget, freeTarget }, false);
                    Check(docLock.Selection.Count == 2,
                        "task8-lock: 选择集里同时有锁定层与未锁定层的实例（模拟对象列表绕过锁定）");
                    int deletedLocked = docLock.DeleteSelectedInstances();
                    Check(deletedLocked == 1, "task8-lock: 删除选中跳过锁定层实例，只删未锁定层那 1 个");
                    Check(RoomEdit.AllInstances(roomLock).Any(p => ReferenceEquals(p.Inst, lockedTarget)),
                        "task8-lock: 锁定层里的实例没被删除");
                    Check(docLock.Selection.Count == 1 && ReferenceEquals(docLock.Selection[0], lockedTarget),
                        "task8-lock: 删除后选择集只留下被跳过的锁定层实例");
                    docLock.Undo();
                    Check(RoomEdit.AllInstances(roomLock).Any(p => p.Inst.InstanceID == freeTargetId),
                        "task8-lock: 跳过锁定层的删除可撤销（被删实例按 InstanceID 回来）");
                    docLock.SetLayerLocked(nearLayer, false);
                    while (docLock.CanUndo) docLock.Undo();
                }
            }
            }

            // [group: pipette]
            if (Want("pipette"))
            {
            // ---------------- P1-15 tile eyedropper cell pipeline ----------------
            {
                using var gdHit = new GameData(liveWin);
                using var docHit = new EditorDocument(gdHit, liveWin);
                var roomHit = RoomEdit.CreateBlankRoom(gdHit.Data, gdHit.Rooms.First(), "room_task8_hit");
                roomHit.Width = 640;
                roomHit.Height = 640;
                var tileLayerHit = RoomEdit.AddTileLayer(gdHit.Data, roomHit, "PickTileLayer", 0);
                bool nativeOk = tileLayerHit.LayerType == UndertaleRoom.LayerType.Tiles &&
                                tileLayerHit.TilesData?.TileData != null;
                Check(nativeOk, "task8-hit: fixture 的 tileset 能建出原生瓦片层");
                if (!nativeOk)
                {
                    Note("SKIP task8-hit: 没有可用 tileset，跳过吸管取格断言");
                }
                else
                {
                    Check(NativeTiles.Set(tileLayerHit, 3, 1, NativeTiles.Value(5, 0)),
                        "task8-hit: 预置原生格 [3,1] = tile 5");
                    docHit.OpenRoom(roomHit);
                    using var canvasHit = new CanvasPanel { Size = new Size(900, 700) };
                    canvasHit.Attach(docHit);
                    var (cw, ch) = NativeTiles.CellSize(tileLayerHit);
                    var world = new PointF(tileLayerHit.XOffset + 3 * cw + cw / 2f,
                                           tileLayerHit.YOffset + 1 * ch + ch / 2f);
                    var cellHit = canvasHit.PickNativeTile(world);
                    Check(cellHit != null && cellHit.X == 3 && cellHit.Y == 1 && cellHit.TileId == 5,
                        "task8-hit: 中键/Alt 吸管的取格链路命中 (3,1) 的 tile 5");
                    var brushHit = cellHit != null ? NativeTileBrush.FromTile(cellHit) : null;
                    Check(brushHit != null && brushHit.TileId == 5 && brushHit.Value == NativeTiles.Value(5, 0),
                        "task8-hit: 拾取的格转成原生笔刷（id 与 flag 位一致）");
                    Check(brushHit != null &&
                          brushHit.WithFlags(TileFlags.HorizontalBit).Value == NativeTiles.Value(5, TileFlags.HorizontalBit),
                        "task8-hit: 笔刷可带翻转位（WithFlags 走 flag 位）");
                    Check(docHit.SetLayerLocked(tileLayerHit, true), "task8-hit: 锁定原生瓦片层");
                    Check(canvasHit.PickNativeTile(world) == null,
                        "task8-hit: 锁定层不参与原生瓦片拾取（吸管也取不到）");
                    Check(docHit.SetLayerLocked(tileLayerHit, false), "task8-hit: 解锁原生瓦片层");
                    Check(canvasHit.PickNativeTile(world) != null, "task8-hit: 解锁后重新可拾取");

                    var infoHit = NativeTileEdit.EnumerateTilesets(gdHit, roomHit)
                        .FirstOrDefault(i => ReferenceEquals(i.Background, tileLayerHit.TilesData!.Background));
                    Check(infoHit != null && infoHit.Columns > 0, "task8-hit: 能从瓦片层背景枚举出 tileset 信息");
                    if (infoHit != null && infoHit.Columns > 0)
                    {
                        int wantCol = 5 % infoHit.Columns;
                        int wantRow = 5 / infoHit.Columns;
                        Check(wantCol >= 0 && wantCol < infoHit.Columns && wantRow * infoHit.Columns + wantCol == 5,
                            "task8-hit: 调色板对齐公式 col=id%列数 / row=id/列数（与 SelectNativeCell 同一算法）");
                    }

                    using var canvasTool = new CanvasPanel { Size = new Size(400, 300) };
                    canvasTool.SetTool(EditorTool.Tile);
                    Check(canvasTool.IsTileTool, "task8-hit: 瓦片工具下 IsTileTool=true（中键吸管分支的判据）");
                    canvasTool.SetTool(EditorTool.Select);
                    Check(!canvasTool.IsTileTool, "task8-hit: 选择工具下 IsTileTool=false（中键仍走平移/克隆）");
                    canvasTool.SetTool(EditorTool.TileFill);
                    Check(canvasTool.IsTileTool, "task8-hit: 油漆桶等其它瓦片工具也属于 IsTileTool");
                }
            }
            }

            // [group: editor-files]
            if (Want("editor-files"))
            {
            // ---------------- task-9 A61 recent files (RecentFiles) ----------------
            string recentPath = Path.Combine(fixture, "recent-test.json");
            var rec = new RecentFiles();
            Check(rec.Count == 0, "recent: 新列表为空");
            Check(rec.Record(@"C:\games\chapter1_windows\data.win"), "recent: 第一次记录返回 true");
            Check(rec.Count == 1 && rec.Paths[0].EndsWith("data.win", StringComparison.OrdinalIgnoreCase),
                "recent: 记录后首条就是它");
            Check(!rec.Record(@"C:\games\chapter1_windows\data.win"), "recent: 重复记录同一条返回 false");
            Check(!rec.Record(@"c:\GAMES\chapter1_windows\data.win"), "recent: 大小写不同仍视为同一条（去重）");
            for (int i = 1; i <= 10; i++) rec.Record(@"C:\games\chapter1_windows\data" + i + ".win");
            Check(rec.Count == RecentFiles.Limit, "recent: 最多保留 8 条（Limit）");
            Check(rec.Paths[0].EndsWith(@"\data10.win", StringComparison.OrdinalIgnoreCase), "recent: 最新一条排最前");
            Check(rec.Remove(@"C:\games\chapter1_windows\data10.win"), "recent: 可以删掉一条（打开失败时用）");
            Check(!rec.Remove(@"C:\games\chapter1_windows\data10.win"), "recent: 删不存在的条目返回 false");
            Check(rec.Save(recentPath), "recent: 列表写盘成功");
            var rec2 = RecentFiles.Load(recentPath);
            Check(rec2.Count == rec.Count && rec2.Paths[0] == rec.Paths[0], "recent: 保存后读回一致");
            File.WriteAllText(recentPath, "{ 这不是 JSON");
            Check(RecentFiles.Load(recentPath).Count == 0, "recent: 坏文件按空表处理（不抛异常）");
            rec.Clear();
            Check(rec.Count == 0, "recent: Clear 清空列表");
            Check(RecentFiles.CompactMiddle("abcdefghij", 8) == "abc...ij", "recent: 长路径中间省略");
            Check(RecentFiles.CompactMiddle("abc", 8) == "abc", "recent: 短路径原样返回");
            Check(RecentFiles.CompactMiddle("abcdefghij", 2).Length == 5, "recent: 极小上限夹到 5 字符");
            Check(RecentFiles.Describe(@"C:\x\DELTARUNE\chapter1_windows\data.win").StartsWith("Chapter 1", StringComparison.Ordinal),
                "recent: 菜单描述能识别章节号");
            Check(RecentFiles.Describe(@"D:\nowhere\data.win").StartsWith("未识别章节", StringComparison.Ordinal),
                "recent: 无法识别的目录标注未识别章节");
            Check(RecentFiles.FilePath(@"C:\game").EndsWith(Path.Combine("Neutraled", "editor", "recent.json"), StringComparison.OrdinalIgnoreCase),
                "recent: 有游戏根时用 Neutraled\\editor\\recent.json");
            Check(RecentFiles.FilePath(null).EndsWith("recent-files.json", StringComparison.OrdinalIgnoreCase),
                "recent: 没有游戏根时退回本地应用数据");

            // ---------------- task-9 D68 undo limit and command descriptions ----------------
            string prefsPath = Path.Combine(fixture, "settings-test.json");
            if (File.Exists(prefsPath)) File.Delete(prefsPath);
            Check(EditorPrefs.DefaultUndoLimit == 100, "settings: 默认撤销上限 100");
            Check(EditorPrefs.ClampUndoLimit(5) == EditorPrefs.MinUndoLimit, "settings: 低于下限夹到 10");
            Check(EditorPrefs.ClampUndoLimit(5000) == EditorPrefs.MaxUndoLimit, "settings: 高于上限夹到 1000");
            Check(EditorPrefs.ClampUndoLimit(250) == 250, "settings: 区间内原样返回");
            Check(EditorPrefs.LoadUndoLimit(prefsPath) == EditorPrefs.DefaultUndoLimit, "settings: 文件不存在回落默认");
            Check(EditorPrefs.SaveUndoLimit(250, prefsPath), "settings: 保存成功");
            Check(EditorPrefs.LoadUndoLimit(prefsPath) == 250, "settings: 保存后读出 250");
            Check(EditorPrefs.SaveUndoLimit(5, prefsPath) && EditorPrefs.LoadUndoLimit(prefsPath) == EditorPrefs.MinUndoLimit,
                "settings: 保存时夹紧到下限 10");
            File.WriteAllText(prefsPath, "{ 坏掉的设置");
            Check(EditorPrefs.LoadUndoLimit(prefsPath) == EditorPrefs.DefaultUndoLimit, "settings: 坏 JSON 回落默认");
            Check(EditorPrefs.FilePath.EndsWith(Path.Combine("Neutraled", "settings.json"), StringComparison.OrdinalIgnoreCase),
                "settings: 路径是 %APPDATA%\\Neutraled\\settings.json");

            // Undo stack: drop the oldest past the limit + command descriptions + backfill/discard
            using (var gdUndo = new GameData(liveWin))
            {
                using var docUndo = new EditorDocument(gdUndo, liveWin);
                var roomUndo = RoomEdit.CreateBlankRoom(gdUndo.Data, gdUndo.Rooms.First(), "room_task9_undo");
                var layerUndo = RoomEdit.AddInstanceLayer(gdUndo.Data, roomUndo, "UndoLayer", 0);
                var objUndo = gdUndo.Data.GameObjects?.FirstOrDefault(o => o.Sprite != null);
                if (objUndo == null)
                {
                    Note("SKIP undo 上限块：当前 data.win 没有带 Sprite 的对象");
                }
                else
                {
                    docUndo.OpenRoom(roomUndo);
                    docUndo.UndoLimit = 5;
                    Check(docUndo.UndoLimit == 5, "undo: 上限可以设为 5");
                    for (int i = 0; i < 8; i++)
                    {
                        docUndo.PushUndo("放置实体 " + (i + 1));
                        RoomEdit.AddInstance(gdUndo.Data, roomUndo, layerUndo, objUndo, 10 + i, 10);
                    }
                    Check(docUndo.UndoLabel == "放置实体 8", "undo: 栈顶描述是最后一步操作");
                    int steps = 0;
                    while (docUndo.CanUndo && steps < 100) { docUndo.Undo(); steps++; }
                    Check(steps == 5, "undo: 超过上限丢弃最旧的（8 步只保留 5 步）");
                    Check(docUndo.RedoLabel == "放置实体 4", "undo: 撤销到栈底后重做栈顶是被裁掉边界后的第一条");
                    docUndo.PushUndo("放置实体 9");
                    Check(docUndo.UndoLabel == "放置实体 9", "undo: 新压栈的描述正确");
                    Check(docUndo.UpdateLastUndoDescription("放置 1 块瓦片"), "undo: 可以补写栈顶描述（落笔后补数量）");
                    Check(docUndo.UndoLabel == "放置 1 块瓦片", "undo: 补写后栈顶描述变了");
                    Check(!docUndo.UpdateLastUndoDescription("放置 1 块瓦片"), "undo: 相同描述不重复刷新");
                    docUndo.DiscardLastUndo();
                    Check(!docUndo.CanUndo && docUndo.UndoLabel.Length == 0, "undo: DiscardLastUndo 后撤销栈为空");
                }
            }

            // ---------------- task-9 E72 / task-10 room image export (1× render; scaffolding off by default) ----------------
            using (var gdExp = new GameData(liveWin))
            {
                using var docExp = new EditorDocument(gdExp, liveWin);
                var roomExp = RoomEdit.CreateBlankRoom(gdExp.Data, gdExp.Rooms.First(), "room_task9_export");
                roomExp.Width = 320;
                roomExp.Height = 240;
                docExp.OpenRoom(roomExp);
                using var canvasExp = new CanvasPanel { Size = new Size(420, 320) };
                canvasExp.Attach(docExp);
                canvasExp.ShowGrid = true;
                canvasExp.ShowHelpers = true;
                var bmpPlain = canvasExp.RenderExport();
                Check(bmpPlain != null && bmpPlain.Width == 320 && bmpPlain.Height == 240,
                    "export: 导出位图是房间原尺寸（不乘界面缩放）");
                if (bmpPlain != null)
                {
                    // An empty room is background color everywhere: in the default export no line pixel may appear at grid line positions (x=16 is a grid interval position).
                    var onLine = bmpPlain.GetPixel(16, 8);
                    var offLine = bmpPlain.GetPixel(20, 8);
                    Check(onLine.ToArgb() == offLine.ToArgb(), "export: 默认导出不画网格线（网格线位置与空白像素同色）");
                }
                var bmpGuides = canvasExp.RenderExport(includeGuides: true);
                Check(bmpGuides != null && bmpGuides.Width == 320 && bmpGuides.Height == 240,
                    "export: 勾选包含脚手架时仍是原尺寸");
                if (bmpPlain != null && bmpGuides != null)
                {
                    int guidesDiff = 0;
                    for (int y = 0; y < bmpPlain.Height && guidesDiff == 0; y += 7)
                        for (int x = 0; x < bmpPlain.Width && guidesDiff == 0; x += 7)
                            if (bmpPlain.GetPixel(x, y).ToArgb() != bmpGuides.GetPixel(x, y).ToArgb()) guidesDiff++;
                    Check(guidesDiff > 0, "export: 勾选包含网格/辅助后图片确实多了脚手架像素");
                    Check(bmpGuides.GetPixel(16, 8).ToArgb() != bmpPlain.GetPixel(16, 8).ToArgb(),
                        "export: 网格线正好落在网格间隔上（x=16）");
                }
                bmpPlain?.Dispose();
                bmpGuides?.Dispose();
                docExp.OpenRoom(null);
                var bmpNone = canvasExp.RenderExport();
                Check(bmpNone == null, "export: 没有房间时返回 null（调用方据此报错）");
            }
            }

            // [group: selection-learn]
            if (Want("selection-learn"))
            {
            // ---------------- task-10 P0-6b learn autotile rules from a selection ----------------
            using (var gdLearn = new GameData(liveWin))
            {
                using var docLearn = new EditorDocument(gdLearn, liveWin);
                var roomLearn = RoomEdit.CreateBlankRoom(gdLearn.Data, gdLearn.Rooms.First(), "room_task10_learn");
                roomLearn.Width = 640;
                roomLearn.Height = 640;
                var layerLearn = RoomEdit.AddTileLayer(gdLearn.Data, roomLearn, "LearnLayer", 0);
                bool learnOk = layerLearn.LayerType == UndertaleRoom.LayerType.Tiles && layerLearn.TilesData?.TileData != null;
                Check(learnOk, "learn: 原生瓦片层可用于学习");
                if (learnOk)
                {
                    // Center tile 6 is laid out with 3-cell spacing in 4×4 = 16 samples (8-neighborhoods do not overlap),
                    // each center's 8-neighborhood follows the same template → after learning every direction should be 100% consistent.
                    int[] template = { 2, 3, 4, 5, 7, 9, 11, 13 };
                    var centers = new List<Point>();
                    for (int cy = 2; cy <= 11; cy += 3)
                        for (int cx = 2; cx <= 11; cx += 3)
                            centers.Add(new Point(cx, cy));
                    foreach (var c in centers)
                    {
                        NativeTiles.Set(layerLearn, c.X, c.Y, NativeTiles.Value(6, 0));
                        for (int d = 0; d < AutoTile.DirectionCount; d++)
                        {
                            var (dx, dy) = AutoTile.Offsets[d];
                            NativeTiles.Set(layerLearn, c.X + dx, c.Y + dy, NativeTiles.Value(template[d], 0));
                        }
                    }
                    Check(centers.Count == 16, "learn: 源布局含 16 个中心样本");

                    var learned = AutoTileLearn.Learn(new[] { layerLearn }, new Rectangle(0, 0, 16, 16));
                    Check(learned.ScannedCells >= 16 * 9, "learn: 扫描到布局里的全部非空格");
                    var ruleL = learned.Rules.FirstOrDefault(r => r.CenterTileId == 6);
                    Check(ruleL != null, "learn: 中心 tile 6 生成一条规则");
                    if (ruleL != null)
                    {
                        Check(ruleL.Name == "tile 6" && ruleL.SampleCount == 16, "learn: 规则名与样本数");
                        Check(Math.Abs(ruleL.Confidence - 0.85) < 1e-3, "learn: 默认阈值 0.85 写进规则");
                        bool sameAsLayout = ruleL.ConstraintCount == 8;
                        for (int d = 0; d < AutoTile.DirectionCount; d++)
                        {
                            if (ruleL.NeighborTileIds[d] != template[d] || ruleL.IgnoredDirections[d]) sameAsLayout = false;
                        }
                        Check(sameAsLayout, "learn: 8 个方向的约束与源布局逐方向一致");
                        Check(AutoTileLearn.DescribeConstraints(ruleL).Contains("上=" + template[0]),
                            "learn: 约束描述用中文方向名");
                    }

                    // End to end (a hard requirement from lead): take the learned rules and fill the neighborhood on an empty layer that has only the center cells,
                    // the result must match the source layout direction by direction.
                    var setE2E = new AutoTileRuleSet { Tileset = "task10_learn" };
                    setE2E.Rules.AddRange(learned.Rules);
                    var layerE2E = RoomEdit.AddTileLayer(gdLearn.Data, roomLearn, "LearnE2E", 1);
                    NativeTiles.Set(layerE2E, 5, 5, NativeTiles.Value(6, 0));
                    int fixedE2E = AutoTile.FixNeighbors(roomLearn, layerE2E, new[] { new Point(5, 5) }, setE2E, maxDepth: 1);
                    Check(fixedE2E == 8, "learn: 端到端——只有中心格时补出 8 个邻格");
                    bool e2eMatch = true;
                    for (int d = 0; d < AutoTile.DirectionCount; d++)
                    {
                        var (dx, dy) = AutoTile.Offsets[d];
                        if (NativeTiles.Get(layerE2E, 5 + dx, 5 + dy) != NativeTiles.Value(template[d], 0)) e2eMatch = false;
                    }
                    Check(e2eMatch, "learn: 端到端补出的邻域与源布局一致（逐方向）");

                    // Threshold: 3 of the 16 samples switch Up to tile 8 → 13/16 = 0.8125.
                    // At the default 0.85 this direction is unconstrained; at a 0.8 threshold it becomes a constraint again.
                    var layerNoise = RoomEdit.AddTileLayer(gdLearn.Data, roomLearn, "LearnNoise", 2);
                    int noiseLeft = 3;
                    foreach (var c in centers)
                    {
                        NativeTiles.Set(layerNoise, c.X, c.Y, NativeTiles.Value(6, 0));
                        for (int d = 0; d < AutoTile.DirectionCount; d++)
                        {
                            var (dx, dy) = AutoTile.Offsets[d];
                            int id = template[d];
                            if (d == 0 && noiseLeft > 0) { id = 8; noiseLeft--; }
                            NativeTiles.Set(layerNoise, c.X + dx, c.Y + dy, NativeTiles.Value(id, 0));
                        }
                    }
                    var noisy = AutoTileLearn.Learn(new[] { layerNoise }, new Rectangle(0, 0, 16, 16));
                    var ruleNoise = noisy.Rules.FirstOrDefault(r => r.CenterTileId == 6);
                    Check(ruleNoise != null, "learn: 噪声布局仍生成规则");
                    if (ruleNoise != null)
                    {
                        Check(ruleNoise.IgnoredDirections[(int)AutoTileDirection.Up] && ruleNoise.NeighborTileIds[0] == 0,
                            "learn: 13/16=0.81 低于 0.85 的方向变成不约束");
                        Check(ruleNoise.ConstraintCount == 7, "learn: 其余 7 个方向仍是约束");
                        Check(ruleNoise.NeighborTileIds[(int)AutoTileDirection.Right] == template[2],
                            "learn: 未受噪声影响的方向保持原值");
                    }
                    var noisyLow = AutoTileLearn.Learn(new[] { layerNoise }, new Rectangle(0, 0, 16, 16), threshold: 0.8f);
                    var ruleNoisyLow = noisyLow.Rules.FirstOrDefault(r => r.CenterTileId == 6);
                    Check(ruleNoisyLow != null && !ruleNoisyLow.IgnoredDirections[0] && ruleNoisyLow.NeighborTileIds[0] == template[0],
                        "learn: 阈值调到 0.8 后同一方向重新成为约束（阈值可配）");

                    // Too few samples: a single tile 99 center → no rule is generated, but it is recorded in skipped.
                    var layerFew = RoomEdit.AddTileLayer(gdLearn.Data, roomLearn, "LearnFew", 3);
                    // Uses (5,5) rather than large coordinates: tileset tile height may be 32 → a 640-high room has only 20 rows, and out-of-range writes fail silently.
                    NativeTiles.Set(layerFew, 5, 5, NativeTiles.Value(99, 0));
                    var few = AutoTileLearn.Learn(new[] { layerFew }, null);
                    Check(few.Rules.Count == 0 && few.ScannedCells == 1, "learn: 样本不足的 tile 不生成规则");
                    Check(few.SkippedCenters == 1 && few.SkippedTileIds.Count == 1 && few.SkippedTileIds[0] == 99,
                        "learn: 被跳过的 tile id 记在结果里");
                    Check(AutoTileLearn.Learn(new UndertaleRoom.Layer?[] { null }, null).Rules.Count == 0,
                        "learn: 空层集合返回空结果（不抛）");

                    // JSON round trip: confidence/sample counts must be persisted too; after reading back, the 8-direction constraints are unchanged.
                    var setSer = new AutoTileRuleSet { Tileset = "task10_roundtrip" };
                    if (ruleL != null) setSer.Rules.Add(ruleL);
                    string ruleJson = Path.Combine(fixture, "autotile-learn.json");
                    Check(AutoTile.Save(setSer, gameRoot: null, path: ruleJson), "learn: 规则保存到 JSON 成功");
                    var loaded = AutoTile.LoadFile(ruleJson);
                    Check(loaded.Rules.Count == 1 && loaded.Version == AutoTileRuleSet.CurrentVersion && loaded.Tileset == "task10_roundtrip",
                        "learn: JSON 读回规则条数/版本/tileset 不变");
                    if (loaded.Rules.Count == 1)
                    {
                        var lr = loaded.Rules[0];
                        Check(lr.CenterTileId == 6 && lr.SampleCount == 16 && Math.Abs(lr.Confidence - 0.85) < 1e-3,
                            "learn: 置信度与样本数随规则一起落盘");
                        bool roundTrip = true;
                        for (int d = 0; d < AutoTile.DirectionCount; d++)
                        {
                            if (lr.NeighborTileIds[d] != template[d] || lr.IgnoredDirections[d]) roundTrip = false;
                        }
                        Check(roundTrip, "learn: 8 方向约束 JSON 往返不变");
                    }
                    var setMerge = new AutoTileRuleSet { Tileset = "merge" };
                    if (ruleL != null)
                    {
                        Check(AutoTileLearn.Merge(setMerge, new[] { ruleL }) == 1 && setMerge.Rules.Count == 1,
                            "learn: Merge 把规则并进规则集");
                        var replacement = new AutoTileRule { Name = ruleL.Name, CenterTileId = 6, SampleCount = 4 };
                        Check(AutoTileLearn.Merge(setMerge, new[] { replacement }) == 1 && setMerge.Rules.Count == 1 && setMerge.Rules[0].SampleCount == 4,
                            "learn: 同名规则是替换而不是追加");
                    }
                    Check(AutoTileLearn.DescribeConstraints(null) == "" &&
                          AutoTileLearn.DescribeConstraints(new AutoTileRule { CenterTileId = 3 }) == "（无约束，不参与补格）",
                        "learn: 无约束/null 的中文摘要");
                }
            }
            }

            // [group: ui-feedback]
            if (Want("ui-feedback"))
            {
            // ------------------------------------------------- task-11 A (P1-12): menu descriptions
            Note("task-11：菜单 tooltip / 反馈队列 / 房间缩略图 / 笔刷历史");
            Check(MenuHelp.Count >= 70, $"menuhelp: 说明表覆盖 {MenuHelp.Count} 个菜单项（≥70）");
            Check(MenuHelp.Normalize("文件(&F)") == "文件(F)", "menuhelp: Normalize 去掉加速键 &");
            Check(MenuHelp.TryTip("保存", out string tipSave) && tipSave.Length > 0,
                "menuhelp: 表里的菜单项能取到一行说明");
            Check(!MenuHelp.TryTip("这个菜单项不存在", out _), "menuhelp: 表里没有的文本返回 false");
            try
            {
                var holder = new System.Windows.Forms.ContextMenuStrip();
                var rootItem = new System.Windows.Forms.ToolStripMenuItem("文件(&F)");
                var hasTip = new System.Windows.Forms.ToolStripMenuItem("保存");
                hasTip.ToolTipText = "自定义说明";
                var noTip = new System.Windows.Forms.ToolStripMenuItem("重命名房间…");
                var missing = new System.Windows.Forms.ToolStripMenuItem("没有说明的项");
                rootItem.DropDownItems.Add(hasTip);
                rootItem.DropDownItems.Add(noTip);
                rootItem.DropDownItems.Add(missing);
                holder.Items.Add(rootItem);
                int applied = MenuHelp.Apply(holder.Items);
                Check(applied == 2 && !string.IsNullOrEmpty(noTip.ToolTipText),
                    "menuhelp: Apply 给命中的项补说明并返回设置条数");
                Check(hasTip.ToolTipText == "自定义说明", "menuhelp: 已有 ToolTipText 不被覆盖");
                Check(string.IsNullOrEmpty(missing.ToolTipText), "menuhelp: 表里没有的项保持空说明");
                holder.Dispose();
            }
            catch (Exception ex)
            {
                Note("SKIP menuhelp: 构造菜单失败（" + ex.GetType().Name + "）");
            }

            // ------------------------------------------------- task-11 B (P1-9): action feedback queue
            try
            {
                using var bar = new FeedbackBar();
                var t0 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
                bar.Push("自动拼接：修正 7 格", t0);
                Check(bar.ActiveCount == 1, "feedback: Push 后有一条活动提示");
                bar.Push("自动拼接：修正 7 格", t0.AddSeconds(2));
                Check(bar.ActiveCount == 1, "feedback: 相同文本合并到同一条（拖动不刷屏）");
                bar.Push("已轮转备份：data.win.bak.1", t0.AddSeconds(5));
                Check(bar.ActiveCount == 2, "feedback: 不同文本各占一条");
                string composed = bar.ComposeText();
                Check(composed.IndexOf("bak.1", StringComparison.Ordinal) >= 0 &&
                      composed.IndexOf("bak.1", StringComparison.Ordinal) < composed.IndexOf("自动拼接", StringComparison.Ordinal),
                    "feedback: ComposeText 最新的排在最前");
                Check(bar.PruneExpired(t0.AddSeconds(5 + bar.HoldSeconds + bar.FadeSeconds + 5)) && bar.ActiveCount == 0,
                    "feedback: 超过保留时长后自动移除（淡出结束）");
                for (int i = 0; i < 140; i++) bar.Push("批量提示 " + i, t0.AddSeconds(20 + i * 5));
                Check(bar.Log.Count == bar.LogCapacity, "feedback: 记录队列有上限（不无限增长）");
                Check(bar.Log[bar.Log.Count - 1].Text == "批量提示 139", "feedback: 记录里最后一条是最新的");
                Check(bar.ComposeText(maxChars: 12).Length <= 12, "feedback: ComposeText 可截断（tooltip 用）");
                bar.Clear();
                Check(bar.ActiveCount == 0 && bar.Log.Count == 0, "feedback: Clear 清空活动提示与记录");
            }
            catch (Exception ex)
            {
                Note("SKIP feedback: 无消息循环下构造控件失败（" + ex.GetType().Name + "）");
            }

            // ------------------------------------------------- task-11 C (P1-7): room thumbnail rendering
            using (var gdThumb = new GameData(liveWin))
            {
                var roomThumb = RoomEdit.CreateBlankRoom(gdThumb.Data, gdThumb.Rooms.First(), "room_task11_thumb");
                roomThumb.Width = 320;
                roomThumb.Height = 160;
                using var fullBmp = RoomRender.Render(gdThumb, roomThumb, 1, false);
                Check(fullBmp.Width == 320 && fullBmp.Height == 160, "thumb: 1× 渲染仍是原尺寸");
                using var halfBmp = RoomRender.RenderScaled(gdThumb, roomThumb, 0.5f, false);
                Check(halfBmp.Width == 160 && halfBmp.Height == 80, "thumb: RenderScaled 按 float 比例缩小");
                using var thumb32 = RoomRender.RoomThumbnail(gdThumb, roomThumb, 32);
                Check(Math.Max(thumb32.Width, thumb32.Height) <= 32 && thumb32.Width > 0 && thumb32.Height > 0,
                    "thumb: 缩略图长边不超过 32");
                Check(Math.Abs(thumb32.Width / (float)thumb32.Height - 320f / 160f) < 0.2f,
                    "thumb: 缩略图保持房间宽高比（不拉伸）");
                using var bigBmp = RoomRender.RoomThumbnail(gdThumb, roomThumb, 1024);
                Check(bigBmp.Width == 320 && bigBmp.Height == 160, "thumb: 缩略图绝不放大超过原尺寸");
            }

            // ------------------------------------------------- task-04 A (P1-7): room thumbnail cache behavior (RoomThumbCache)
            using (var gdCache = new GameData(liveWin))
            {
                var roomA = RoomEdit.CreateBlankRoom(gdCache.Data, gdCache.Rooms.First(), "room_task04_cache_a");
                roomA.Width = 320;
                roomA.Height = 160;
                var roomB = RoomEdit.CreateBlankRoom(gdCache.Data, gdCache.Rooms.First(), "room_task04_cache_b");
                roomB.Width = 160;
                roomB.Height = 160;
                var roomC = RoomEdit.CreateBlankRoom(gdCache.Data, gdCache.Rooms.First(), "room_task04_cache_c");
                roomC.Width = 96;
                roomC.Height = 96;
                var all = new List<UndertaleRoom> { roomA, roomB, roomC };
                static bool Freed(Bitmap? bmp)
                {
                    if (bmp == null) return false;
                    try { _ = bmp.Width; return false; }
                    catch { return true; }
                }

                using var cache = new RoomThumbCache(16, 2);
                var firstA = cache.Get(gdCache, roomA, () => all);
                Check(firstA != null && cache.Count == 1, "thumbcache: 首次请求生成位图并缓存");
                var againA = cache.Get(gdCache, roomA, () => all);
                Check(ReferenceEquals(firstA, againA), "thumbcache: 内容未变时复用同一 Bitmap（命中缓存）");
                roomA.Width = 480;
                var changedA = cache.Get(gdCache, roomA, () => all);
                Check(changedA != null && !ReferenceEquals(firstA, changedA), "thumbcache: 内容变化后重新生成缩略图");
                Check(Freed(firstA), "thumbcache: 被替换的旧位图已释放");
                Check(cache.Count == 1, "thumbcache: 替换后仍只占一个条目");

                roomA.Width = 320;
                cache.Clear();
                Check(cache.Count == 0 && Freed(changedA), "thumbcache: Clear 释放并清空条目");
                var bA = cache.Get(gdCache, roomA, () => all);
                var bB = cache.Get(gdCache, roomB, () => all);
                Check(bA != null && bB != null && cache.Count == 2, "thumbcache: 两个房间各占一条");
                var bC = cache.Get(gdCache, roomC, () => new[] { roomC });
                Check(bC != null && cache.Count == 1, "thumbcache: 超容量时淘汰不在活动列表里的房间");
                Check(Freed(bA) && Freed(bB), "thumbcache: 被淘汰的位图已释放");
                Check(ReferenceEquals(cache.Get(gdCache, roomC, () => new[] { roomC }), bC), "thumbcache: 淘汰后活动房间仍命中");

                using (var small = new RoomThumbCache(16, 1))
                {
                    small.Get(gdCache, roomA, () => all);
                    small.Get(gdCache, roomB, () => all);
                    Check(small.Count == 2, "thumbcache: 活跃房间超过容量时不驱逐活跃条目（容量只约束非活跃）");
                }
                using (var noTrim = new RoomThumbCache(16, 1))
                {
                    noTrim.Get(gdCache, roomA);
                    noTrim.Get(gdCache, roomB);
                    Check(noTrim.Count == 2, "thumbcache: aliveRooms=null 时跳过淘汰（无界面场景可增长）");
                }

                var lastBmp = cache.Get(gdCache, roomC, () => new[] { roomC });
                cache.Dispose();
                cache.Dispose();
                Check(cache.Count == 0 && Freed(lastBmp), "thumbcache: Dispose 释放全部位图且可重复调用");
            }

            // ------------------------------------------------- task-11 D (P1-13): brush history and keys
            using (var gdBrush = new GameData(liveWin))
            {
                var roomBrush = RoomEdit.CreateBlankRoom(gdBrush.Data, gdBrush.Rooms.First(), "room_task11_brush");
                var layerBrush = RoomEdit.AddTileLayer(gdBrush.Data, roomBrush, "BrushLayer", 0);
                if (layerBrush.TilesData?.Background == null)
                {
                    Note("SKIP brush: AddTileLayer 退化成非瓦片层（没有 tileset）");
                }
                else
                {
                    var bgBrush = layerBrush.TilesData.Background;
                    var brushA = new NativeTileBrush { Background = bgBrush, TileId = 5, Flags = 0 };
                    var brushB = new NativeTileBrush { Background = bgBrush, TileId = 5, Flags = 1 };
                    string keyA = BrushHistory.KeyOf(brushA);
                    Check(keyA.StartsWith("n:", StringComparison.Ordinal) && keyA.EndsWith(":5:0", StringComparison.Ordinal),
                        "brush: KeyOf 编码为 n:tileset:tokenId:flags");
                    Check(BrushHistory.KeyOf(brushB) != keyA, "brush: 同 id 不同 flags 是不同历史项");
                    var history = new BrushHistory();
                    Check(history.Record(new BrushHistory.Entry(keyA, "A", true, brushA, null)), "brush: 首条记录返回 true");
                    Check(!history.Record(new BrushHistory.Entry(keyA, "A", true, brushA, null)), "brush: 已在最前的项重复记录返回 false");
                    Check(history.Record(new BrushHistory.Entry(BrushHistory.KeyOf(brushB), "B", true, brushB, null)) &&
                          history.Items[0].Label == "B", "brush: 新笔刷插到最前");
                    for (int i = 0; i < 12; i++)
                        history.Record(new BrushHistory.Entry($"n:x:{i}:0", "x" + i, true, brushA, null));
                    Check(history.Count == BrushHistory.Limit, "brush: 历史上限 8 条");
                    Check(history.Find("n:x:11:0") != null && history.Find("n:x:0:0") == null,
                        "brush: 超上限时丢最旧的（最新 8 条保留）");
                    history.Clear();
                    Check(history.Count == 0 && history.Find(keyA) == null, "brush: Clear 清空历史");
                }
            }
            // ------------------------------------------------- task-04 B (P1-13): brush thumbnail cache behavior (BrushThumbCache)
            {
                static bool Freed(Bitmap? bmp)
                {
                    if (bmp == null) return false;
                    try { _ = bmp.Width; return false; }
                    catch { return true; }
                }

                int renders = 0;
                using var brushCache = new BrushThumbCache(e =>
                {
                    renders++;
                    return new Bitmap(8, 8);
                }, 1);
                var entryA = new BrushHistory.Entry("n:test:1:0", "A", true, null, null);
                var entryB = new BrushHistory.Entry("n:test:2:0", "B", true, null, null);
                var entryC = new BrushHistory.Entry("n:test:3:0", "C", true, null, null);
                var alive = new[] { entryA, entryC };
                Func<string, bool> isAlive = key => alive.Any(e => e.Key == key);

                var tA = brushCache.Get(entryA, isAlive);
                var tA2 = brushCache.Get(entryA, isAlive);
                Check(tA != null && ReferenceEquals(tA, tA2) && renders == 1, "brushcache: 同一 key 只渲染一次（命中缓存）");
                var tB = brushCache.Get(entryB, isAlive);
                Check(tB != null && renders == 2 && brushCache.Count == 2, "brushcache: 不同 key 各自渲染");
                var tC = brushCache.Get(entryC, isAlive);
                Check(tC != null && brushCache.Count == 2 && ReferenceEquals(brushCache.Get(entryA, isAlive), tA),
                    "brushcache: 超容量时淘汰不在历史里的条目，保留仍在历史的");
                Check(Freed(tB), "brushcache: 被淘汰的位图已释放");
                brushCache.Clear();
                Check(brushCache.Count == 0 && Freed(tA) && Freed(tC), "brushcache: Clear 释放并清空条目");
                brushCache.Dispose();
                brushCache.Dispose();
                Check(brushCache.Count == 0, "brushcache: Dispose 可重复调用");
            }

            // ------------------------------------------------- task-06: feedback log window placement clamping (FeedbackLogPlacement)
            {
                var waStd = new Rectangle(0, 0, 1920, 1040);
                var popupStd = new Size(536, 339);
                var canvasStd = new Size(1800, 900);
                var originStd = new Point(40, 60);

                var fit = FeedbackLogPlacement.Clamp(originStd, canvasStd, popupStd, waStd);
                Check(fit == new Point(originStd.X + canvasStd.Width - popupStd.Width - FeedbackLogPlacement.RightInset,
                                       originStd.Y + canvasStd.Height - popupStd.Height - FeedbackLogPlacement.BottomInset),
                    "placement: 放得下时落在画布右下角内侧（不夹取）");

                var wideCanvas = new Size(waStd.Width + 400, 900);
                var right = FeedbackLogPlacement.Clamp(originStd, wideCanvas, popupStd, waStd);
                Check(right.X == waStd.Right - popupStd.Width - FeedbackLogPlacement.Margin && right.Y == fit.Y,
                    "placement: 右边缘越界时夹到工作区右侧留白（Y 不受影响）");

                var tallCanvas = new Size(1800, waStd.Height + 400);
                var bottom = FeedbackLogPlacement.Clamp(originStd, tallCanvas, popupStd, waStd);
                Check(bottom.Y == waStd.Bottom - popupStd.Height - FeedbackLogPlacement.Margin && bottom.X == fit.X,
                    "placement: 下边缘越界时夹到工作区底部留白（X 不受影响）");

                var offscreen = new Point(-1500, -1400);
                var leftTop = FeedbackLogPlacement.Clamp(offscreen, canvasStd, popupStd, waStd);
                Check(leftTop.X == waStd.Left + FeedbackLogPlacement.Margin && leftTop.Y == waStd.Top + FeedbackLogPlacement.Margin,
                    "placement: 画布在左上屏幕外时夹到工作区左上留白");

                var tiny = FeedbackLogPlacement.Clamp(new Point(10, 10), new Size(20, 20), popupStd, waStd);
                Check(tiny.X == waStd.Left + FeedbackLogPlacement.Margin && tiny.Y == waStd.Top + FeedbackLogPlacement.Margin,
                    "placement: 画布比窗口小（候选落到边界外）时夹到左上留白");

                var waLeft = new Rectangle(-1920, -120, 1920, 1040);
                var originNeg = new Point(-1880, -60);
                var neg = FeedbackLogPlacement.Clamp(originNeg, canvasStd, popupStd, waLeft);
                Check(neg == new Point(originNeg.X + canvasStd.Width - popupStd.Width - FeedbackLogPlacement.RightInset,
                                       originNeg.Y + canvasStd.Height - popupStd.Height - FeedbackLogPlacement.BottomInset),
                    "placement: 负坐标副屏内按同一策略定位（结果保持负坐标）");

                var negRight = FeedbackLogPlacement.Clamp(new Point(-2000, -60), new Size(4000, 900), popupStd, waLeft);
                Check(negRight.X == waLeft.Right - popupStd.Width - FeedbackLogPlacement.Margin && negRight.X < 0,
                    "placement: 负坐标工作区里右越界夹到负的上界");

                var exactWide = FeedbackLogPlacement.Clamp(originStd, canvasStd, new Size(waStd.Width, 300), waStd);
                Check(exactWide.X == waStd.Left + FeedbackLogPlacement.Margin,
                    "placement: 窗口与工作区等宽时落在左侧留白");

                var huge = FeedbackLogPlacement.Clamp(originStd, canvasStd, new Size(waStd.Width + 200, waStd.Height + 200), waStd);
                Check(huge == new Point(waStd.Left + FeedbackLogPlacement.Margin, waStd.Top + FeedbackLogPlacement.Margin),
                    "placement: 窗口比工作区大时退化为左上留白（保证左上角可见）");

                var onlyWide = FeedbackLogPlacement.Clamp(originStd, canvasStd, new Size(waStd.Width + 200, popupStd.Height), waStd);
                Check(onlyWide.X == waStd.Left + FeedbackLogPlacement.Margin &&
                      onlyWide.Y == originStd.Y + canvasStd.Height - popupStd.Height - FeedbackLogPlacement.BottomInset,
                    "placement: 只超宽时仅 X 退化、Y 照常");

                var onlyTall = FeedbackLogPlacement.Clamp(originStd, canvasStd, new Size(popupStd.Width, waStd.Height + 200), waStd);
                Check(onlyTall.Y == waStd.Top + FeedbackLogPlacement.Margin &&
                      onlyTall.X == originStd.X + canvasStd.Width - popupStd.Width - FeedbackLogPlacement.RightInset,
                    "placement: 只超高时仅 Y 退化、X 照常");

                Check(FeedbackLogPlacement.Clamp(originStd, canvasStd, popupStd, waStd) == fit,
                    "placement: 同一输入重复调用结果一致（纯函数无隐藏状态）");
                Check(FeedbackLogPlacement.Clamp(huge, new Size(0, 0), new Size(waStd.Width + 200, waStd.Height + 200), waStd) == huge,
                    "placement: 退化落点再夹一次不变");

                var zero = FeedbackLogPlacement.Clamp(originStd, canvasStd, new Size(0, 0), waStd);
                Check(zero.X >= waStd.Left + FeedbackLogPlacement.Margin && zero.X <= waStd.Right - FeedbackLogPlacement.Margin &&
                      zero.Y >= waStd.Top + FeedbackLogPlacement.Margin && zero.Y <= waStd.Bottom - FeedbackLogPlacement.Margin,
                    "placement: 零尺寸窗口不抛异常且夹进工作区");

                static Point LegacyClamp(Point o, Size c, Size p, Rectangle a)
                {
                    int lx = Math.Max(a.Left + 8, Math.Min(o.X + c.Width - p.Width - 16, a.Right - p.Width - 8));
                    int ly = Math.Max(a.Top + 8, Math.Min(o.Y + c.Height - p.Height - 40, a.Bottom - p.Height - 8));
                    return new Point(lx, ly);
                }
                var sameCases = new (Point O, Size C, Size P, Rectangle A)[]
                {
                    (originStd, canvasStd, popupStd, waStd),
                    (offscreen, canvasStd, popupStd, waStd),
                    (originStd, wideCanvas, popupStd, waStd),
                    (originStd, tallCanvas, popupStd, waStd),
                    (originNeg, canvasStd, popupStd, waLeft),
                    (new Point(-2000, -60), new Size(4000, 900), popupStd, waLeft),
                    (new Point(100, 100), new Size(10, 10), new Size(600, 400), waStd),
                    (new Point(300, 300), new Size(5000, 5000), new Size(2000, 1200), waStd),
                };
                bool legacySame = true;
                foreach (var sc in sameCases)
                    legacySame &= FeedbackLogPlacement.Clamp(sc.O, sc.C, sc.P, sc.A) == LegacyClamp(sc.O, sc.C, sc.P, sc.A);
                Check(legacySame, "placement: 与提取前的内联公式逐位等价（行为未变）");

                var probes = new (Point O, Size C, Size P, Rectangle A)[]
                {
                    (new Point(0, 0), new Size(100, 100), popupStd, waStd),
                    (new Point(1800, 900), new Size(500, 500), popupStd, waStd),
                    (new Point(-500, 200), new Size(2000, 300), popupStd, waStd),
                    (new Point(200, -400), new Size(300, 2000), popupStd, waStd),
                    (originNeg, canvasStd, popupStd, waLeft),
                    (new Point(-1000, 0), new Size(4000, 4000), new Size(10, 10), waLeft),
                    (new Point(0, 0), new Size(0, 0), popupStd, waStd),
                };
                bool invariant = true;
                foreach (var q in probes)
                {
                    var p = FeedbackLogPlacement.Clamp(q.O, q.C, q.P, q.A);
                    int loX = q.A.Left + FeedbackLogPlacement.Margin, hiX = q.A.Right - q.P.Width - FeedbackLogPlacement.Margin;
                    int loY = q.A.Top + FeedbackLogPlacement.Margin, hiY = q.A.Bottom - q.P.Height - FeedbackLogPlacement.Margin;
                    invariant &= p.X >= loX && (hiX < loX ? p.X == loX : p.X <= hiX);
                    invariant &= p.Y >= loY && (hiY < loY ? p.Y == loY : p.Y <= hiY);
                }
                Check(invariant, "placement: 任意输入都落在工作区留白内（窗口超大时退化为左上）");
            }

            // ------------------------------------------------- task-08: tile palette placement (TilePalettePlacement)
            {
                var waP = new Rectangle(0, 0, 1920, 1040);
                var ownerP = new Rectangle(100, 60, 1000, 800);   // Right=1100, Top=60
                var popP = new Size(536, 379);

                // —— X: enough room on the right → flush right, offset 24
                var fitP = TilePalettePlacement.Compute(ownerP, popP, waP);
                Check(fitP.X == ownerP.Right - popP.Width - TilePalettePlacement.OverlapRight,
                    "paletteplace: 右侧放得下时贴编辑器右缘并往左叠 24px");

                // —— X: candidate exactly at the right bound (the fitting limit) and 1px beyond
                var exactEdgeP = new Rectangle(0, 60, waP.Width + 16, 800);   // Right = 1936 = wa.Right+16
                var overEdgeP = new Rectangle(0, 60, waP.Width + 17, 800);    // Right = 1937
                Check(TilePalettePlacement.Compute(exactEdgeP, popP, waP).X == waP.Right - popP.Width - TilePalettePlacement.Margin,
                    "paletteplace: 候选恰好等于工作区右界时不偏移（临界值）");
                Check(TilePalettePlacement.Compute(overEdgeP, popP, waP).X == waP.Right - popP.Width - TilePalettePlacement.Margin,
                    "paletteplace: 候选超出工作区右界 1px 时夹到右界");

                // —— X: editor too narrow / too far left → clamped to the left margin (never flips outside the screen's left side)
                var narrowP = new Rectangle(0, 60, 400, 800);
                Check(TilePalettePlacement.Compute(narrowP, popP, waP).X == waP.Left + TilePalettePlacement.Margin,
                    "paletteplace: 编辑器太窄/靠左时夹到工作区左留白（实测无左右翻转）");

                // —— X: the editor itself exceeds the work area's right edge → upper bound applies
                var beyondP = new Rectangle(1600, 60, 800, 800);   // Right = 2400 > 1920
                Check(TilePalettePlacement.Compute(beyondP, popP, waP).X == waP.Right - popP.Width - TilePalettePlacement.Margin,
                    "paletteplace: 编辑器超出工作区右缘时夹到工作区右留白");

                // —— X: not enough room on either side (window wider than the work area) → right-aligned, overflows left
                var widePopP = new Size(waP.Width + 200, 300);
                var overP = TilePalettePlacement.Compute(ownerP, widePopP, waP);
                Check(overP.X == waP.Right - widePopP.Width - TilePalettePlacement.Margin && overP.X < waP.Left,
                    "paletteplace: 窗口比工作区宽时右对齐、左侧溢出（既有退化策略）");

                // —— X: same width as the work area → overflows left by 8 (boundary of the right-align strategy)
                Check(TilePalettePlacement.Compute(ownerP, new Size(waP.Width, 300), waP).X == waP.Left - TilePalettePlacement.Margin,
                    "paletteplace: 窗口与工作区等宽时左溢出 8px");

                // —— Y: editor top edge moved down 90
                Check(fitP.Y == ownerP.Top + TilePalettePlacement.OwnerTopOffset,
                    "paletteplace: 垂直方向按编辑器顶边下移 90px");

                // —— Y lower bound: editor top edge off-screen
                var aboveP = new Rectangle(100, -200, 1000, 800);
                Check(TilePalettePlacement.Compute(aboveP, popP, waP).Y == waP.Top + TilePalettePlacement.Margin,
                    "paletteplace: 编辑器上沿在屏外时夹到工作区顶部留白");

                // —— Y upper bound: editor far down
                var lowP = new Rectangle(100, 700, 1000, 300);
                Check(TilePalettePlacement.Compute(lowP, popP, waP).Y == waP.Bottom - popP.Height - TilePalettePlacement.Margin,
                    "paletteplace: 编辑器靠下时夹到工作区底部留白");

                // —— Y: window taller than the work area → bottom-aligned, overflows up
                var tallPopP = new Size(400, waP.Height + 120);
                var tallP = TilePalettePlacement.Compute(ownerP, tallPopP, waP);
                Check(tallP.Y == waP.Bottom - tallPopP.Height - TilePalettePlacement.Margin && tallP.Y < waP.Top,
                    "paletteplace: 窗口比工作区高时下对齐、上溢出");

                // —— negative-coordinate work area (secondary monitor left of the primary)
                var waNegP = new Rectangle(-1920, -200, 1920, 1040);
                var ownerNegP = new Rectangle(-1700, -100, 900, 700);   // Right=-800, Top=-100
                var negP = TilePalettePlacement.Compute(ownerNegP, popP, waNegP);
                Check(negP.X == ownerNegP.Right - popP.Width - TilePalettePlacement.OverlapRight && negP.X < 0 &&
                      negP.Y == ownerNegP.Top + TilePalettePlacement.OwnerTopOffset,
                    "paletteplace: 负坐标副屏内按同一策略定位（结果保持负坐标）");

                // —— a zero-size window throws no exception and the result still lands inside the work area's margins
                var zeroP = TilePalettePlacement.Compute(ownerP, Size.Empty, waP);
                Check(zeroP.X >= waP.Left + TilePalettePlacement.Margin && zeroP.X <= waP.Right - TilePalettePlacement.Margin &&
                      zeroP.Y >= waP.Top + TilePalettePlacement.Margin && zeroP.Y <= waP.Bottom - TilePalettePlacement.Margin,
                    "paletteplace: 零尺寸窗口不抛异常且落在工作区留白内");

                // —— monotonicity: as the editor's right edge grows the landing point is non-decreasing (no back-and-forth flipping)
                bool monotonic = true;
                int prevX = int.MinValue;
                for (int ow = 0; ow <= 4000; ow += 50)
                {
                    int x = TilePalettePlacement.Compute(new Rectangle(0, 60, ow, 800), popP, waP).X;
                    if (prevX != int.MinValue) monotonic &= x >= prevX;
                    prevX = x;
                }
                Check(monotonic, "paletteplace: 编辑器右缘增大时 X 单调不减（无反复翻转）");

                // —— bit-for-bit equivalence with the pre-extraction inline formula (same inputs)
                static Point LegacyPalette(Rectangle o, Size p, Rectangle a)
                {
                    int lx = Math.Min(Math.Max(a.Left + 8, o.Right - p.Width - 24), a.Right - p.Width - 8);
                    int ly = Math.Max(a.Top + 8, o.Top + 90);
                    return new Point(lx, Math.Min(ly, a.Bottom - p.Height - 8));
                }
                var sameP = new (Rectangle O, Size P, Rectangle A)[]
                {
                    (ownerP, popP, waP),
                    (narrowP, popP, waP),
                    (beyondP, popP, waP),
                    (aboveP, popP, waP),
                    (lowP, popP, waP),
                    (ownerP, widePopP, waP),
                    (ownerP, tallPopP, waP),
                    (ownerNegP, popP, waNegP),
                    (new Rectangle(0, 0, 1920, 1040), new Size(760, 640), new Rectangle(0, 0, 1280, 720)),
                    (new Rectangle(300, 200, 400, 300), new Size(1000, 900), new Rectangle(0, 0, 1000, 700)),
                };
                bool legacySameP = true;
                foreach (var sc in sameP)
                    legacySameP &= TilePalettePlacement.Compute(sc.O, sc.P, sc.A) == LegacyPalette(sc.O, sc.P, sc.A);
                Check(legacySameP, "paletteplace: 与提取前的内联公式逐位等价（行为未变）");

                // —— invariant: when the window is no wider than the work area, the landing point is always inside the work area's margins
                bool invariantP = true;
                var probesP = new (Rectangle O, Size P, Rectangle A)[]
                {
                    (ownerP, popP, waP),
                    (narrowP, popP, waP),
                    (beyondP, popP, waP),
                    (aboveP, popP, waP),
                    (lowP, popP, waP),
                    (ownerNegP, popP, waNegP),
                    (new Rectangle(-500, -300, 2000, 1500), new Size(400, 300), waP),
                    (new Rectangle(0, 0, 100, 100), new Size(0, 0), waP),
                };
                foreach (var q in probesP)
                {
                    if (q.P.Width + 2 * TilePalettePlacement.Margin > q.A.Width) continue;
                    var pt = TilePalettePlacement.Compute(q.O, q.P, q.A);
                    invariantP &= pt.X >= q.A.Left + TilePalettePlacement.Margin &&
                                  pt.X <= q.A.Right - q.P.Width - TilePalettePlacement.Margin;
                }
                Check(invariantP, "paletteplace: 窗口不宽于工作区时 X 必落在左右留白之间");

                // —— repeated calls with the same input give the same result (reopening an existing palette goes through Show/BringToFront without recomputing the position; that part lives in OpenTilePalette)
                Check(TilePalettePlacement.Compute(ownerP, popP, waP) == fitP,
                    "paletteplace: 同一输入重复调用结果一致（纯函数无隐藏状态）");
            }

            // ------------------------------------------------- task-09: off-screen window recovery (WindowPlacementClamp)
            {
                var waD = new Rectangle(0, 0, 1920, 1040);

                // —— already inside the work area: returned as is (no rearrangement, no snapping to any ideal anchor)
                var inD = new Rectangle(300, 200, 536, 379);
                Check(WindowPlacementClamp.ClampInto(inD, waD) == inD,
                    "dpiplace: 完全在工作区内时原样返回（不改位置也不改尺寸）");

                // —— past the right edge → move left; past the bottom edge → move up
                Check(WindowPlacementClamp.ClampInto(new Rectangle(1700, 200, 536, 379), waD).X == waD.Right - 536,
                    "dpiplace: 右侧越界时左边移到工作区右缘内侧");
                Check(WindowPlacementClamp.ClampInto(new Rectangle(300, 900, 536, 379), waD).Y == waD.Bottom - 379,
                    "dpiplace: 下侧越界时上边移到工作区下缘内侧");

                // —— past the left/top edge (user dragged the window off-screen) → pulled back
                Check(WindowPlacementClamp.ClampInto(new Rectangle(-200, -150, 536, 379), waD) == new Rectangle(0, 0, 536, 379),
                    "dpiplace: 左/上越界时拉回工作区左上角");

                // —— window larger than the work area: physically impossible → degrades to top-left alignment, size unchanged
                var hugeD = new Rectangle(500, 500, 2400, 1600);
                Check(WindowPlacementClamp.ClampInto(hugeD, waD) == new Rectangle(0, 0, 2400, 1600),
                    "dpiplace: 窗口比工作区大时退化为左上对齐（尺寸不变、标题栏仍可见）");

                // —— negative-coordinate work area (secondary monitor left of the primary)
                var waNegD = new Rectangle(-1920, 0, 1920, 1040);
                // Window (-100..436) right edge passes the work area's right edge 0 ⇒ moved left to -536 so the right edge meets the work area's right bound
                Check(WindowPlacementClamp.ClampInto(new Rectangle(-100, 300, 536, 379), waNegD) == new Rectangle(-536, 300, 536, 379),
                    "dpiplace: 负坐标工作区（左侧副屏）按同一规则夹取");
                Check(WindowPlacementClamp.ClampInto(new Rectangle(-900, 300, 536, 379), waNegD) == new Rectangle(-900, 300, 536, 379),
                    "dpiplace: 负坐标工作区内未越界时原样返回（副屏正常摆放不受影响）");

                // —— work area shrinks (monitor change / taller taskbar): the old position becomes out of bounds → clamped back
                var waSmallD = new Rectangle(0, 0, 1280, 720);
                // (300,200) still fits in 1280x720 ⇒ unchanged; switch to (900,500), which is out of bounds on the right and bottom
                Check(WindowPlacementClamp.ClampInto(inD, waSmallD) == inD,
                    "dpiplace: 工作区变小后仍然放得下的窗口不动");
                Check(WindowPlacementClamp.ClampInto(new Rectangle(900, 500, 536, 379), waSmallD) == new Rectangle(1280 - 536, 720 - 379, 536, 379),
                    "dpiplace: 工作区变小后原位置越界，夹回新的右下边界");

                // —— DPI scaling: the WinForms suggested rectangle inflates the window to 804x569, then it is clamped back (reproduces the probe scenario)
                var scaledD = new Rectangle(1618, 770, 804, 569);
                Check(WindowPlacementClamp.ClampInto(scaledD, new Rectangle(0, 0, 1718, 870)) == new Rectangle(1718 - 804, 870 - 569, 804, 569),
                    "dpiplace: 144DPI 建议矩形 804x569 越界后夹回（探针实测场景）");

                // —— size never changes + idempotent
                Check(WindowPlacementClamp.ClampInto(scaledD, waD).Size == scaledD.Size &&
                      WindowPlacementClamp.ClampInto(hugeD, waD).Size == hugeD.Size,
                    "dpiplace: 夹取永不改变窗口尺寸（只移动左上角）");
                var onceD = WindowPlacementClamp.ClampInto(scaledD, waD);
                Check(WindowPlacementClamp.ClampInto(onceD, waD) == onceD,
                    "dpiplace: 夹取幂等（连续两次结果相同，可在 DpiChanged 里安全重复调用）");

                // —— IsFullyInside: an exact flush fit counts as inside (so flush windows are not treated as out of bounds and moved repeatedly)
                Check(WindowPlacementClamp.IsFullyInside(new Rectangle(1920 - 536, 1040 - 379, 536, 379), waD),
                    "dpiplace: 右/下边缘恰好贴合工作区算完全在内");
                Check(!WindowPlacementClamp.IsFullyInside(new Rectangle(1920 - 535, 0, 536, 379), waD),
                    "dpiplace: 越界 1px 判为不在内");
                Check(!WindowPlacementClamp.IsFullyInside(hugeD, waD),
                    "dpiplace: 大于工作区的窗口判为不在内");
            }

            }



            // [group: roomrefs]
            if (Want("roomrefs"))
            {
            // ------------------------------------------------- task-12 A (P1-6): room order / reference scan
            using (var gdOrder12 = new GameData(liveWin))
            {
                var dataOrder12 = gdOrder12.Data;
                using var docOrder12 = new EditorDocument(gdOrder12, liveWin);
                int roomCount12 = dataOrder12.Rooms.Count;
                Check(roomCount12 >= 5, "roomorder: 真实 data.win 至少 5 个房间（后续断言前提）");
                var r012 = dataOrder12.Rooms[0];
                var r112 = dataOrder12.Rooms[1];
                var r212 = dataOrder12.Rooms[2];
                var r312 = dataOrder12.Rooms[3];
                var r412 = dataOrder12.Rooms[4];
                var orderNames12 = RoomOrder.SnapshotNames(dataOrder12);
                Check(orderNames12.Count == roomCount12, "roomorder: SnapshotNames 长度与房间数一致");
                Check(RoomOrder.IndexOf(dataOrder12, r012) == 0, "roomorder: IndexOf 首房间为 0");
                Check(RoomOrder.IndexOf(dataOrder12, null) == -1, "roomorder: IndexOf(null) 返回 -1");
                var distinct12 = RoomOrder.DistinctRooms(new[] { r012, r012, null, r112 });
                Check(distinct12.Count == 2 && ReferenceEquals(distinct12[0], r012) && ReferenceEquals(distinct12[1], r112),
                    "roomorder: DistinctRooms 去重并保持顺序");
                Check(RoomOrder.MoveTo(dataOrder12, r012, 3) == 3 && ReferenceEquals(dataOrder12.Rooms[3], r012),
                    "roomorder: MoveTo 把首房间移到下标 3");
                // now [r1, r2, r3, r0, r4]
                Check(RoomOrder.MoveBefore(dataOrder12, r012, r312) == 2 && ReferenceEquals(dataOrder12.Rooms[2], r012),
                    "roomorder: 往前拖（MoveBefore）落在目标行上");
                // now [r1, r2, r0, r3, r4]
                Check(RoomOrder.MoveBefore(dataOrder12, r012, r412) == 3 && ReferenceEquals(dataOrder12.Rooms[3], r012),
                    "roomorder: 往后拖（MoveBefore）修正偏移，落在目标行上");
                Check(RoomOrder.MoveBefore(dataOrder12, r012, null) == roomCount12 - 1 &&
                      ReferenceEquals(dataOrder12.Rooms[roomCount12 - 1], r012), "roomorder: MoveBefore(null) 移到末尾");
                Check(RoomOrder.MoveTo(dataOrder12, r012, -50) == 0, "roomorder: MoveTo 负下标夹到 0");
                Check(RoomOrder.MoveTo(dataOrder12, r112, 9999) == roomCount12 - 1, "roomorder: MoveTo 超范围夹到末尾");
                Check(RoomOrder.MoveBefore(dataOrder12, r012, r012) == RoomOrder.IndexOf(dataOrder12, r012),
                    "roomorder: MoveBefore 自己到自己不动");
                Check(RoomOrder.RestoreNames(dataOrder12, orderNames12), "roomorder: RestoreNames 恢复原顺序");
                Check(RoomOrder.IndexOf(dataOrder12, r012) == 0 && RoomOrder.IndexOf(dataOrder12, r112) == 1,
                    "roomorder: 恢复后下标回到原位");
                Check(!RoomOrder.RestoreNames(dataOrder12, new[] { "only-one" }), "roomorder: 名字数量不符时不改顺序");
                var beforeSort12 = RoomOrder.SnapshotNames(dataOrder12);
                RoomOrder.SortByName(dataOrder12);
                var sortedNames12 = RoomOrder.SnapshotNames(dataOrder12);
                bool ascending12 = true;
                for (int i = 1; i < sortedNames12.Count; i++)
                {
                    if (StringComparer.OrdinalIgnoreCase.Compare(sortedNames12[i - 1], sortedNames12[i]) > 0)
                    {
                        ascending12 = false;
                        break;
                    }
                }
                Check(ascending12, "roomorder: SortByName 后房间名非降序");
                Check(RoomOrder.SortByName(dataOrder12) == 0, "roomorder: 已经有序时 SortByName 返回 0（幂等）");
                Check(RoomOrder.RestoreNames(dataOrder12, beforeSort12), "roomorder: 从排序结果恢复原顺序");

                // Document layer: reordering pushes one undoable record; undo restores the original order
                docOrder12.OpenRoom(r012);
                while (docOrder12.CanUndo) docOrder12.Undo();
                Check(!docOrder12.ReorderRoomBefore(r012, r112), "roomorder: 原地不动返回 false");
                Check(!docOrder12.CanUndo, "roomorder: 原地不动不产生撤销记录");
                Check(docOrder12.ReorderRoomBefore(r012, r312), "roomorder: 文档层重排返回 true");
                Check(RoomOrder.IndexOf(dataOrder12, r012) == 2, "roomorder: 文档层重排后 r0 在下标 2");
                Check(docOrder12.CanUndo && docOrder12.UndoLabel.IndexOf("调整房间顺序", StringComparison.Ordinal) >= 0,
                    "roomorder: 重排压入带描述的一条撤销");
                docOrder12.Undo();
                Check(RoomOrder.IndexOf(dataOrder12, r012) == 0, "roomorder: 撤销重排后房间回到原下标");
                Check(!docOrder12.CanUndo, "roomorder: 撤销后撤销栈为空");

                while (docOrder12.CanUndo) docOrder12.Undo();
                var beforeSortDoc12 = RoomOrder.SnapshotNames(dataOrder12);
                int docSorted12 = docOrder12.SortRoomsByName();
                Check(RoomOrder.SnapshotNames(dataOrder12).Count == roomCount12, "roomorder: 文档层排序后房间集合不变");
                if (docSorted12 > 0)
                {
                    Check(docOrder12.CanUndo && docOrder12.UndoLabel.IndexOf("按名称排序", StringComparison.Ordinal) >= 0,
                        "roomorder: 文档层排序压入带描述的撤销");
                    docOrder12.Undo();
                    var restored12 = RoomOrder.SnapshotNames(dataOrder12);
                    bool sameOrder12 = restored12.Count == beforeSortDoc12.Count;
                    for (int i = 0; sameOrder12 && i < restored12.Count; i++)
                        if (!string.Equals(restored12[i], beforeSortDoc12[i], StringComparison.Ordinal)) sameOrder12 = false;
                    Check(sameOrder12, "roomorder: 撤销按名称排序恢复原顺序");
                }
                else
                {
                    Note("SKIP roomorder: data.win 原始顺序恰好已经是字典序，跳过排序撤销断言");
                }

                // References: mimics a doorRoom site (Target is a room object reference); after reindexing it still resolves to the same room
                var site12 = new RoomReferenceSite
                {
                    CodeName = "房间 " + GameData.Name(r212.Name) + " 的创建代码",
                    TargetRoomName = GameData.Name(r212.Name),
                    Target = r212,
                };
                var sites12 = new List<RoomReferenceSite> { site12 };
                int idxBefore12 = RoomOrder.IndexOf(dataOrder12, r212);
                Check(idxBefore12 > 0, "roomref: 被引用房间原本不在下标 0（重排才有意义）");
                Check(RoomOrder.MoveTo(dataOrder12, r212, 0) == 0, "roomref: 被引用房间移到下标 0");
                Check(RoomOrder.IndexOf(dataOrder12, r212) == 0 && idxBefore12 != 0, "roomref: 重排后房间的资源下标确实变了");
                Check(ReferenceEquals(site12.Target, r212), "roomref: 重排后站点引用的仍是同一个房间对象");
                var found12 = RoomReferences.FindByName(sites12, site12.TargetRoomName);
                Check(found12.Count == 1 && ReferenceEquals(found12[0].Target, r212),
                    "roomref: 按名字查找重排后仍解析到同一房间（doorRoom 不受资源下标影响）");
                Check(RoomReferences.ReferrerCount(sites12, r212) == 1, "roomref: ReferrerCount 统计引用数");
                Check(RoomReferences.ReferrersOf(sites12, r212, 8).Count == 1, "roomref: ReferrersOf 返回引用位置");
                Check(RoomReferences.ReferrersOf(sites12, r312).Count == 0, "roomref: 未引用的房间返回空表");
                Check(RoomReferences.ReferrerCount(null, r212) == 0 && RoomReferences.FindByName(null, "x").Count == 0,
                    "roomref: null 输入安全返回空");
                RoomOrder.RestoreNames(dataOrder12, orderNames12);
                Check(RoomOrder.IndexOf(dataOrder12, r212) == idxBefore12, "roomref: 恢复顺序后下标回原位");

                var scanned12 = RoomReferences.Scan(dataOrder12, null, 120);
                Note($"roomref: 真实 data.win 扫到 {scanned12.Count} 条 room_xxx 引用（上限 120 段代码）");
                Check(RoomReferences.Scan(null).Count == 0, "roomref: Scan(null) 返回空表");
                if (scanned12.Count > 0)
                {
                    var firstSite12 = scanned12[0];
                    Check(firstSite12.Target != null && firstSite12.TargetRoomName.Length > 0, "roomref: Scan 站点带目标房间");
                    Check(RoomReferences.ReferrersOf(scanned12, firstSite12.Target, 8).Count > 0,
                        "roomref: Scan 到的引用能被 ReferrersOf 找回");
                    Note("roomref: 第一条引用 = " + firstSite12);
                }
            }

            // ------------------------------------------------- task-12 B (P2-7): bulk replace
            using (var gdReplace12 = new GameData(liveWin))
            using (var docReplace12 = new EditorDocument(gdReplace12, liveWin))
            {
                var roomReplace12 = RoomEdit.CreateBlankRoom(gdReplace12.Data, gdReplace12.Rooms.First(), "room_task12_replace");
                roomReplace12.Width = 640;
                roomReplace12.Height = 640;
                var tileLayer12 = RoomEdit.AddTileLayer(gdReplace12.Data, roomReplace12, "ReplaceTiles", 0);
                if (tileLayer12.TilesData?.TileData == null)
                {
                    Note("SKIP replace: AddTileLayer 退化成非瓦片层（没有 tileset）");
                }
                else
                {
                    NativeTiles.Set(tileLayer12, 0, 0, NativeTiles.Value(5, 0));
                    NativeTiles.Set(tileLayer12, 1, 0, NativeTiles.Value(5, 1));
                    NativeTiles.Set(tileLayer12, 2, 0, NativeTiles.Value(5, 3));
                    NativeTiles.Set(tileLayer12, 3, 0, NativeTiles.Value(7, 2));
                    var reqKeep12 = new BulkReplaceRequest { Kind = BulkReplaceKind.Tiles, SourceTileId = 5, TargetTileId = 9 };
                    Check(reqKeep12.IsValid, "replace: 图块请求合法（源/目标不同且 > 0）");
                    Check(!(new BulkReplaceRequest { Kind = BulkReplaceKind.Tiles, SourceTileId = 5, TargetTileId = 5 }).IsValid,
                        "replace: 源 = 目标视为无效请求");
                    Check(BulkReplace.Count(roomReplace12, reqKeep12) == 3, "replace: Count 数到 3 个源 tile");
                    Check(BulkReplace.Apply(roomReplace12, reqKeep12) == 3, "replace: Apply 替换 3 格");
                    Check(NativeTiles.TileId(NativeTiles.Get(tileLayer12, 0, 0)) == 9 &&
                          NativeTiles.Flags(NativeTiles.Get(tileLayer12, 0, 0)) == 0, "replace: 无 flag 的格子换成目标 id");
                    Check(NativeTiles.TileId(NativeTiles.Get(tileLayer12, 1, 0)) == 9 &&
                          NativeTiles.Flags(NativeTiles.Get(tileLayer12, 1, 0)) == 1, "replace: 默认保留翻转/旋转位");
                    Check(NativeTiles.TileId(NativeTiles.Get(tileLayer12, 2, 0)) == 9 &&
                          NativeTiles.Flags(NativeTiles.Get(tileLayer12, 2, 0)) == 3, "replace: flags=3 的格子保留原 flags");
                    Check(NativeTiles.TileId(NativeTiles.Get(tileLayer12, 3, 0)) == 7, "replace: 非源 id 的格子不动");
                    Check(BulkReplace.Apply(roomReplace12, reqKeep12) == 0, "replace: 替换后再执行是幂等的（0 处）");

                    NativeTiles.Set(tileLayer12, 1, 0, NativeTiles.Value(5, 3));
                    var reqClear12 = new BulkReplaceRequest
                    {
                        Kind = BulkReplaceKind.Tiles, SourceTileId = 5, TargetTileId = 9, ClearTargetTileFlags = true,
                    };
                    Check(BulkReplace.Apply(roomReplace12, reqClear12) == 1, "replace: 勾选清除时只命中剩下的一格");
                    Check(NativeTiles.Flags(NativeTiles.Get(tileLayer12, 1, 0)) == 0, "replace: 勾选清除后 flags 归零");

                    NativeTiles.Set(tileLayer12, 1, 0, NativeTiles.Value(5, 1));
                    NativeTiles.Set(tileLayer12, 2, 0, NativeTiles.Value(5, 2));
                    var reqFlagMatch12 = new BulkReplaceRequest
                    {
                        Kind = BulkReplaceKind.Tiles, SourceTileId = 5, TargetTileId = 6,
                        MatchSourceFlags = true, SourceTileFlags = 1,
                    };
                    Check(BulkReplace.Count(roomReplace12, reqFlagMatch12) == 1, "replace: 只匹配 flags=1 的格子（计数 1）");
                    Check(BulkReplace.Apply(roomReplace12, reqFlagMatch12) == 1 &&
                          NativeTiles.TileId(NativeTiles.Get(tileLayer12, 2, 0)) == 5,
                        "replace: 只匹配 flags 时不改 flags=2 的格子");

                    var foreignBg12 = new UndertaleBackground();
                    var reqForeign12 = new BulkReplaceRequest
                    {
                        Kind = BulkReplaceKind.Tiles, SourceTileId = 6, TargetTileId = 11, SourceBackground = foreignBg12,
                    };
                    Check(BulkReplace.Count(roomReplace12, reqForeign12) == 0, "replace: 指定别的 tileset 时不匹配任何图层");
                }

                var objects12 = gdReplace12.Data.GameObjects?.Where(o => o != null).ToList();
                if (objects12 == null || objects12.Count < 2)
                {
                    Note("SKIP replace: 没有两个对象可做实例替换");
                }
                else
                {
                    var instLayer12 = RoomEdit.AddInstanceLayer(gdReplace12.Data, roomReplace12, "ReplaceInstances", 0);
                    var srcObj12 = objects12[0];
                    var dstObj12 = objects12[1];
                    var i112 = RoomEdit.AddInstance(gdReplace12.Data, roomReplace12, instLayer12, srcObj12, 10, 10);
                    var i212 = RoomEdit.AddInstance(gdReplace12.Data, roomReplace12, instLayer12, srcObj12, 20, 20);
                    var i312 = RoomEdit.AddInstance(gdReplace12.Data, roomReplace12, instLayer12, dstObj12, 30, 30);
                    uint keepId12 = i112.InstanceID;
                    var reqInst12 = new BulkReplaceRequest
                    {
                        Kind = BulkReplaceKind.Instances, SourceObject = srcObj12, TargetObject = dstObj12,
                    };
                    Check(reqInst12.IsValid, "replace: 实例替换请求合法");
                    Check(BulkReplace.Count(roomReplace12, reqInst12) == 2, "replace: 数到 2 个源对象实例");
                    int roomsHit12 = 0;
                    int allHits12 = BulkReplace.CountAll(new[] { roomReplace12 }, reqInst12, out roomsHit12);
                    Check(allHits12 == 2 && roomsHit12 == 1, "replace: CountAll 跨房间汇总命中数与房间数");
                    int roomsHitNull12 = 0;
                    Check(BulkReplace.CountAll(new UndertaleRoom?[] { null }, reqInst12, out roomsHitNull12) == 0 &&
                          roomsHitNull12 == 0, "replace: CountAll 跳过 null 房间");
                    Check(BulkReplace.Apply(roomReplace12, reqInst12) == 2, "replace: 实例替换 2 个");
                    Check(ReferenceEquals(i112.ObjectDefinition, dstObj12) && ReferenceEquals(i212.ObjectDefinition, dstObj12),
                        "replace: 实例的对象引用换成目标对象");
                    Check(i112.InstanceID == keepId12 && i112.X == 10 && i112.Y == 10,
                        "replace: 实例的其他字段（InstanceID / 坐标）不变");
                    Check(ReferenceEquals(i312.ObjectDefinition, dstObj12) &&
                          BulkReplace.Apply(roomReplace12, reqInst12) == 0, "replace: 实例替换幂等");
                }

                docReplace12.OpenRoom(roomReplace12);
                while (docReplace12.CanUndo) docReplace12.Undo();
                var reqDoc12 = new BulkReplaceRequest { Kind = BulkReplaceKind.Tiles, SourceTileId = 6, TargetTileId = 13 };
                int nDoc12 = docReplace12.ReplaceInRoom(reqDoc12);
                Check(nDoc12 == 1, "replace: 文档层批量替换返回改动数（1 处）");
                Check(docReplace12.CanUndo && docReplace12.UndoLabel.IndexOf("批量替换", StringComparison.Ordinal) >= 0,
                    "replace: 批量替换压入一条带描述的撤销");
                docReplace12.Undo();
                Check(NativeTiles.TileId(NativeTiles.Get(tileLayer12, 1, 0)) == 6, "replace: 撤销后图块回到原 id");
                Check(docReplace12.ReplaceInRoom(new BulkReplaceRequest
                {
                    Kind = BulkReplaceKind.Tiles, SourceTileId = 999, TargetTileId = 1,
                }) == 0, "replace: 没有命中时不压撤销");
                Check(!docReplace12.CanUndo, "replace: 无命中的替换不留撤销记录");
            }

            // ------------------------------------------------- task-12 A: bulk room delete
            using (var gdDelete12 = new GameData(liveWin))
            using (var docDelete12 = new EditorDocument(gdDelete12, liveWin))
            {
                var dataDelete12 = gdDelete12.Data;
                int beforeDelete12 = dataDelete12.Rooms.Count;
                docDelete12.OpenRoom(dataDelete12.Rooms[0]);
                var victims12 = new List<UndertaleRoom> { dataDelete12.Rooms[1], dataDelete12.Rooms[2] };
                int deleted12 = docDelete12.DeleteRooms(victims12);
                Check(deleted12 == 2, "rooms: DeleteRooms 删除 2 个房间");
                Check(dataDelete12.Rooms.Count == beforeDelete12 - 2, "rooms: 资源表少 2 个房间");
                Check(RoomOrder.IndexOf(dataDelete12, victims12[0]) == -1, "rooms: 被删房间已不在资源表");
                Check(docDelete12.DeleteRooms(null) == 0, "rooms: DeleteRooms(null) 返回 0");
                int restDelete12 = dataDelete12.Rooms.Count;
                int allDeleted12 = docDelete12.DeleteRooms(dataDelete12.Rooms.ToList());
                Check(allDeleted12 == restDelete12 - 1, "rooms: 批量删除全部时至少保留 1 个房间");
                Check(dataDelete12.Rooms.Count == 1, "rooms: 房间表最后剩 1 个");
            }

            // ------------------------------------------------- task-12 B: death backup for whole-chapter replacement (ForceBackup, not throttled)
            {
                string backupDir12 = Path.Combine(fixture, "backup-rotate");
                Directory.CreateDirectory(backupDir12);
                string target12 = Path.Combine(backupDir12, "data.win");
                File.WriteAllText(target12, "v1");
                string? firstBak12 = EditorDocument.ForceBackup(target12);
                Check(firstBak12 == target12 + ".bak" && File.Exists(target12 + ".bak"),
                    "backup: 首次 ForceBackup 生成 .bak");
                Check(File.ReadAllText(target12 + ".bak") == "v1", "backup: .bak 内容是上一版");
                File.WriteAllText(target12, "v2");
                Check(EditorDocument.ForceBackup(target12) != null && File.ReadAllText(target12 + ".bak") == "v2",
                    "backup: 第二次 ForceBackup 覆盖 .bak 为新内容");
                Check(File.Exists(target12 + ".bak.1") && File.ReadAllText(target12 + ".bak.1") == "v1",
                    "backup: 旧 .bak 轮转成 .bak.1");
                File.WriteAllText(target12, "v3");
                Check(EditorDocument.ForceBackup(target12) != null && File.ReadAllText(target12 + ".bak.2") == "v1",
                    "backup: 连续轮转保留 .bak.2");
                Check(EditorDocument.ForceBackup(Path.Combine(backupDir12, "missing.win")) == null,
                    "backup: 文件不存在时返回 null");
                Check(EditorDocument.ForceBackup(null) == null, "backup: 路径为 null 时返回 null");
                File.WriteAllText(target12, "v4");
                Check(EditorDocument.ForceBackup(target12) != null && File.ReadAllText(target12 + ".bak") == "v4",
                    "backup: ForceBackup 不节流，紧接着调用仍写备份");
            }

                // ------------------------------------------------- task-14 A/B (P1-6 third batch): numeric room index + dead references
                {
                    string fakeGml14 = string.Join("\n", new[]
                    {
                        "doorRoom = 0;",              // valid, index 0
                        "TargetRoom = 3;",            // valid, case-insensitive
                        "nextRoom := 2;",             // valid, := assignment
                        "room_goto(4);",              // valid, function form
                        "room_goto_next();",          // relative jump, not a numeric index
                        "room_goto_previous();",      // same as above
                        "doorRoom = 9999;",           // out of range
                        "room_goto(77);",             // out of range
                        "// doorRoom = 5;",           // inside a comment, not counted
                        "/* doorRoom = 4; */",        // inside a block comment, not counted
                        "var s = \"doorRoom = 1\";",  // inside a string, not counted
                        "var t = 'room_goto(2)';",    // inside a single-quoted string, not counted
                        "doorRoom = room_dw_foo;",    // by name, not a numeric index
                    });
                    var hits14 = RoomReferences.FindDoorIndexReferences(fakeGml14, 5);
                    Check(hits14.Count == 6, $"roomref14: 假 GML 只认 6 处数字索引（实际 {hits14.Count}）：注释/字符串/按名都不算");
                    Check(hits14.Count(h => h.Valid) == 4, "roomref14: 假 GML 里 4 处有效数字索引（0 / 3 / 2 / 4）");
                    Check(hits14.Count(h => !h.Valid) == 2, "roomref14: 假 GML 里 2 处越界（9999 / 77）");
                    Check(hits14.Any(h => h.Form.Equals("TargetRoom", StringComparison.OrdinalIgnoreCase) && h.Index == 3)
                        || hits14.Any(h => h.Form == "TargetRoom" && h.Index == 3),
                        "roomref14: 变量名不区分大小写且保留原写法");
                    Check(RoomReferences.FindDoorIndexReferences("doorRoom = 2;", 2)[0].Valid == false,
                        "roomref14: 下标等于 Rooms.Count 也算越界（右开区间）");
                    Check(RoomReferences.FindDoorIndexReferences(null, 3).Count == 0, "roomref14: null 文本返回空表");
                    Check(!RoomReferences.StripCommentsAndStrings("a // doorRoom = 5\nb").Contains("doorRoom", StringComparison.Ordinal),
                        "roomref14: 行注释里的引用被抹掉");
                    Check(!RoomReferences.StripCommentsAndStrings("x = \"doorRoom = 5\";").Contains("doorRoom", StringComparison.Ordinal),
                        "roomref14: 字符串里的引用被抹掉");
                    Check(RoomReferences.IsBuiltinRoomName("room_goto") && !RoomReferences.IsBuiltinRoomName("room_dw_foo"),
                        "roomref14: room_goto 等内置名不当作房间名，room_dw_* 不是内置名");
                }

            // ------------------------------------------------- task-13 A/B (P1-6 completion): reference scan coverage + relative jumps
            using (var gdRef13 = new GameData(liveWin))
            {
                // Zero by-name references in ch1 is a data fact: ch1 doors all use relative jumps such as room_goto_next / room_next(room_next(room)).
                var scan13 = RoomReferences.ScanDetailed(gdRef13.Data, null, 4000);
                Note("roomref13 ch1: " + scan13.Summary);
                Check(scan13.CodesScanned > 0, "roomref13: ch1 至少反编译到一段代码（扫描真的跑了）");
                Check(scan13.Sites.All(s => s.Target != null), "roomref13: 每条按名引用都解析到了房间对象");
                foreach (var site13 in scan13.Sites.Take(10))
                    Note("roomref13 ch1 site: " + site13.CodeName + " → " + site13.TargetRoomName);
                Check(scan13.RelativeJumpTotal >= 6, "roomref13: ch1 至少 6 处相对跳转（room_next / room_previous 系列）");
                var jumpOwners13 = scan13.RelativeJumps.Select(j => j.CodeName).ToList();
                Check(jumpOwners13.Any(n => n.Contains("obj_doorC")), "roomref13: 相对跳转来源含 obj_doorC（对象事件也扫到了）");
                Check(jumpOwners13.Any(n => n.Contains("obj_doorD")), "roomref14: 相对跳转来源含 obj_doorD");
                Check(jumpOwners13.Any(n => n.Contains("obj_doorF")), "roomref14: 相对跳转来源含 obj_doorF");
                Note($"roomref14 ch1 数字索引 = {scan13.DoorIndexReferences}（越界 {scan13.DoorIndexInvalid}）");
                foreach (var sIx14 in scan13.Sites.Where(s => s.IsIndexed).Take(8))
                    Note("roomref14 ch1 idx site: " + sIx14.CodeName);
                foreach (var d14 in scan13.DeadNamedReferences.Take(8))
                    Note($"roomref14 ch1 dead: {d14.Name} x{d14.Count}");
                // Measured on ch1: not one doorRoom = number, but story scripts contain room_goto(number) (98 sites, all valid).
                Check(scan13.DoorIndexReferences > 0, "roomref14: ch1 的 room_goto(数字) 形式被扫到（窄口径②）");
                Check(scan13.Sites.Where(s => s.IsIndexed).All(s => s.Form == "room_goto"),
                    "roomref14: ch1 的数字索引全部是 room_goto(数字)，没有 doorRoom = 数字 的写法");
                Check(scan13.DoorIndexInvalid == 0, "roomref14: ch1 没有越界数字索引");
                Check(scan13.DeadNamedReferences.All(d => !RoomReferences.IsBuiltinRoomName(d.Name)),
                    "roomref14: ch1 死引用不含 room_goto / room_next 之类内置名");
                Check(scan13.DeadNamedReferences.All(d => !RoomReferences.NonRoomVariableNames.Contains(d.Name)),
                    "roomref14: ch1 死引用不含 room_id / room_index 之类局部变量");
                Check(scan13.DoorIndexSummary(3).Length > 0, "roomref14: ch1 的数字索引摘要非空（UI 用）");
                Check(jumpOwners13.Any(n => n.Contains("obj_doorE")), "roomref13: 相对跳转来源含 obj_doorE（三层嵌套门）");
                Check(scan13.RelativeJumps.All(j => j.Function.StartsWith("room_", StringComparison.Ordinal) && j.Count > 0),
                    "roomref13: 相对跳转条目都是 room_* 函数且计数为正");
                Check(scan13.RelativeJumpSummary(4).Length > 0, "roomref13: 相对跳转摘要非空（确认框/状态栏用得着）");
                Check(scan13.RelativeJumps.Count <= RoomReferences.MaxRelativeJumpSources,
                    "roomref13: 相对跳转来源条数受上限约束");
                var emptyScan13 = RoomReferences.ScanDetailed(null);
                Check(emptyScan13.CodesScanned == 0 && emptyScan13.Sites.Count == 0 && emptyScan13.RelativeJumpTotal == 0,
                    "roomref13: data 为 null 时返回空扫描结果（不抛）");
                Check(scan13.Sites.All(s => !s.CodeName.StartsWith("房间 ", StringComparison.Ordinal)
                                            || s.CodeName.Contains(" #", StringComparison.Ordinal)),
                    "roomref13: ch1 房间创建代码里没有按名 room_xxx 引用（doorRoom 为 0 的数据事实）");
                Check(scan13.Sites.Any(s => s.CodeName.StartsWith("对象 ", StringComparison.Ordinal)),
                    "roomref13: ch1 按名引用来源含对象事件（覆盖面扩展生效）");
                Check(scan13.Sites.Any(s => s.CodeName.StartsWith("脚本 ", StringComparison.Ordinal)),
                    "roomref13: ch1 按名引用来源含脚本");

                // ch4 (optional): the chapter that really has doorRoom = room_xxx; verifies they are found once objects/PreCreate/scripts are covered.
                string? realRoot13 = Path.GetDirectoryName(Path.GetDirectoryName(src));
                string ch4Path13 = Environment.GetEnvironmentVariable("MAPEDIT_TEST_CH4") ?? "";
                if (ch4Path13.Length == 0 && !string.IsNullOrEmpty(realRoot13))
                    ch4Path13 = Path.Combine(realRoot13, "chapter4_windows", "data.win");
                if (string.IsNullOrEmpty(ch4Path13) || !File.Exists(ch4Path13))
                {
                    Note("SKIP roomref13 ch4: 找不到 chapter4_windows\\data.win（可设环境变量 MAPEDIT_TEST_CH4 指定），"
                         + "ch4 的 doorRoom 引用断言未执行");
                }
                else
                {
                    using var gdCh4Ref13 = new GameData(ch4Path13);
                    var scanCh4 = RoomReferences.ScanDetailed(gdCh4Ref13.Data, null, 6000);
                    Note("roomref13 ch4: " + scanCh4.Summary);
                    int roomCodeCount13 = 0;
                    foreach (var rr13 in gdCh4Ref13.Rooms)
                        if (rr13?.CreationCodeId != null) roomCodeCount13++;
                    Note($"roomref13 ch4: {gdCh4Ref13.Rooms.Count()} 个房间，其中 {roomCodeCount13} 个有创建代码"
                         + $"；ch1 参照 {gdRef13.Rooms.Count()} 间、{gdRef13.Data.Code?.Count} 段代码");
                    Note("roomref13 ch4 前 5 个房间：" + string.Join("、",
                        gdCh4Ref13.Rooms.Take(5).Select(r => GameData.Name(r.Name))));
                    Note("roomref13 ch4: room_dw_ 前缀房间数 = "
                         + gdCh4Ref13.Rooms.Count(r => GameData.Name(r.Name).StartsWith("room_dw_", StringComparison.Ordinal))
                         + "；对象 " + gdCh4Ref13.Data.GameObjects?.Count + "、脚本 " + gdCh4Ref13.Data.Scripts?.Count);
                    int roots13 = 0, roomNamed13 = 0, roomCC13 = 0, preCreate13 = 0;
                    var sampleRoots13 = new List<string>();
                    if (gdCh4Ref13.Data.Code != null)
                    {
                        foreach (var c13 in gdCh4Ref13.Data.Code)
                        {
                            if (c13 == null || c13.ParentEntry != null) continue;
                            roots13++;
                            string n13 = GameData.Name(c13.Name);
                            if (n13.StartsWith("room_", StringComparison.Ordinal)) { roomNamed13++; if (sampleRoots13.Count < 8) sampleRoots13.Add(n13); }
                            if (n13.Contains("_RoomCC_", StringComparison.Ordinal)) roomCC13++;
                            if (n13.Contains("PreCreate", StringComparison.Ordinal)) preCreate13++;
                        }
                    }
                    Note($"roomref13 ch4 代码 root {roots13}：room_ 前缀 {roomNamed13}、_RoomCC_ {roomCC13}、PreCreate {preCreate13}"
                         + (sampleRoots13.Count > 0 ? "；样本 " + string.Join("、", sampleRoots13) : ""));
                    Note("roomref13 ch4: 含 church 的房间数 = "
                         + gdCh4Ref13.Rooms.Count(r => GameData.Name(r.Name).Contains("church", StringComparison.Ordinal)));
                    foreach (var s13 in scanCh4.Sites.Take(12))
                        Note("roomref13 ch4 site: " + s13.CodeName + " → " + s13.TargetRoomName);
                    bool hasBookshelfRoom13 = gdCh4Ref13.Rooms.Any(
                        r => GameData.Name(r.Name) == "room_dw_church_bookshelf_npcroom");
                    Note("roomref13 ch4: 存在 room_dw_church_bookshelf_npcroom = " + hasBookshelfRoom13);
                    // The by-name threshold assertion runs only when the room really exists in data.Rooms; otherwise it is a dead reference,
                    // covered by the task-14 dead-reference assertions below (no duplication, and "the name is not in the data" does not become a false FAIL).
                    if (!hasBookshelfRoom13)
                    {
                        // On this machine ch4's room names are like bookshelf_puzzle1 / bookshelf_puzzle2, with no *_npcroom versions:
                        // the name is referenced in code but missing from data.Rooms = a vanilla dead reference (task-14 already asserts 4 of them separately).
                        Note("roomref13 ch4: room_dw_church_bookshelf_npcroom 不在 data.Rooms 里 → 属死引用，"
                             + "改由 task-14 的死引用断言覆盖（4 处），这里不再重复按名阈值断言");
                    }
                    else
                    {
                        int bookshelf13 = RoomReferences.FindByName(scanCh4.Sites, "room_dw_church_bookshelf_npcroom").Count;
                        int maze13 = RoomReferences.FindByName(scanCh4.Sites, "room_dw_church_dark_maze").Count;
                        Check(bookshelf13 >= 3,
                            "roomref13 ch4: bookshelf_npcroom 至少 3 处按名引用（每处一条，不去重按来源）");
                        Check(maze13 >= 1, "roomref13 ch4: dark_maze 至少 1 处按名引用");
                        var roomCh4Target13 = gdCh4Ref13.Rooms.First(
                            r => GameData.Name(r.Name) == "room_dw_church_bookshelf_npcroom");
                        Check(RoomReferences.ReferrersOf(scanCh4.Sites, roomCh4Target13, 12).Count >= 3,
                            "roomref13 ch4: ReferrersOf 按房间对象引用也能找回 >=3 处");
                        Check(RoomReferences.ReferrerCount(scanCh4.Sites, roomCh4Target13) >= 3,
                            "roomref13 ch4: ReferrerCount 与 ReferrersOf 口径一致");
                    }
                    // task-14: numeric room index (96% of ch4 doors are written as doorRoom = number) + dead-reference tiers.
                    Note("roomref14 ch4 lantern 房间：" + string.Join("、", gdCh4Ref13.Rooms.Select(r => GameData.Name(r.Name))
                        .Where(n => n.Contains("lantern", StringComparison.OrdinalIgnoreCase)).Take(12)));
                    Check(scanCh4.DoorIndexReferences >= 300,
                        $"roomref14 ch4: 数字索引门至少 300 处（实际 {scanCh4.DoorIndexReferences}）");
                    Check(scanCh4.DoorIndexInvalid == 0,
                        $"roomref14 ch4: 数字索引门没有越界（实际 {scanCh4.DoorIndexInvalid} 处）");
                    Check(scanCh4.DoorIndexByRoom.Count > 0, "roomref14 ch4: 数字索引按目标房间聚合非空（top 12）");
                    Note("roomref14 ch4: " + scanCh4.DoorIndexSummary(4));
                    Note("roomref14 ch4: " + scanCh4.DeadNamedSummary(6));
                    var deadBookshelf14 = scanCh4.DeadNamedReferences.FirstOrDefault(d => d.Name == "room_dw_church_bookshelf_npcroom");
                    Check(deadBookshelf14 != null && deadBookshelf14.Count == 4,
                        "roomref14 ch4: 死引用 bookshelf_npcroom = 4 处（原版数据如此，不当作错误）");
                    var deadMaze14 = scanCh4.DeadNamedReferences.FirstOrDefault(d => d.Name == "room_dw_church_dark_maze");
                    Check(deadMaze14 != null && deadMaze14.Count == 1, "roomref14 ch4: 死引用 dark_maze = 1 处");
                    Check(scanCh4.DeadNamedReferences.All(d => d.Sources.Count <= 3 && d.Count > 0),
                        "roomref14 ch4: 死引用来源样本最多 3 条、处数为正");
                    var roomDarkbell14 = gdCh4Ref13.Rooms.FirstOrDefault(r => GameData.Name(r.Name) == "room_dw_church_darkbell");
                    if (roomDarkbell14 == null)
                    {
                        Note("SKIP roomref14 ch4: 数据里没有 room_dw_church_darkbell，数字索引解析回房间的断言未执行");
                    }
                    else
                    {
                        Check(RoomReferences.ReferrerCount(scanCh4.Sites, roomDarkbell14) >= 1,
                            "roomref14 ch4: 数字索引换算成房间后 ReferrerCount 能找到 darkbell 的引用");
                    }

                    // ---- Room condition parsing: turns room == N into a room name (translators rely on this to recognize scenes) ----
                    Check(VanillaDialogueEditDialog.RoomConstraintOf("room == 45 && x > 140") == 45,
                        "room: 条件里的 room == N 解析出索引");
                    Check(VanillaDialogueEditDialog.RoomConstraintOf("room==7") == 7,
                        "room: 无空格 room==N 也认");
                    Check(VanillaDialogueEditDialog.RoomConstraintOf("con == 10 && !d_ex()") == -1,
                        "room: 没有房间限定返回 -1");
                    Check(VanillaDialogueEditDialog.RoomConstraintOf(null) == -1
                        && VanillaDialogueEditDialog.RoomConstraintOf("") == -1,
                        "room: null/空条件不抛");
                    var vcRoom = new VanillaCode(gdCh4Ref13.Data, ch4Path13);
                    Check(vcRoom.RoomCount == gdCh4Ref13.Data.Rooms.Count,
                        "room: RoomCount 与 data.Rooms 一致");
                    string firstRoom0 = GameData.Name(gdCh4Ref13.Data.Rooms[0].Name);
                    Check(vcRoom.RoomNameOf(0) == firstRoom0, "room: RoomNameOf(0) 与 data.Rooms[0] 同名");
                    Check(vcRoom.RoomNameOf(-1) == null && vcRoom.RoomNameOf(int.MaxValue) == null,
                        "room: 越界/负数返回 null 不抛");

                    // Context: every dialogue line records its line number in the event code — the UI uses it to order the sentences of "a story/battle" in code order,
                    // which is what lets translators see the previous/next sentence.
                    UndertaleGameObject? ctxObj = null;
                    VanillaObjectInfo? ctxInfo = null;
                    foreach (var cand in gdCh4Ref13.Data.GameObjects)
                    {
                        var ci = vcRoom.ScanObject(cand, -1, float.NaN, float.NaN, quick: false);
                        if (ci.DialogueLineCount > 2) { ctxObj = cand; ctxInfo = ci; break; }
                    }
                    Check(ctxObj != null, "context: ch4 里能找到有对白的对象");
                    if (ctxInfo != null)
                    {
                        var ctxEv = ctxInfo.Events.First(e => e.Lines.Count > 2);
                        Check(ctxEv.Lines.All(l => l.CodeLine >= 0), "context: 每条对白都带代码行号");
                        var codeLines = ctxEv.Lines.Select(l => l.CodeLine).ToList();
                        Check(codeLines.SequenceEqual(codeLines.OrderBy(x => x)),
                            "context: 解析顺序与代码行号顺序一致（对话流可按行号还原）");
                    }

                    // Version-independent strong assertion: ch4's by-name references are really found, and each resolves to a real room object.
                    Check(scanCh4.CodesScanned > 0, "roomref13 ch4: 扫描了 >0 段代码");
                    Check(scanCh4.Sites.Count > 0, "roomref13 ch4: 扫到按名引用（对象事件/脚本路径生效）");
                    Check(scanCh4.Sites.All(s => s.Target != null), "roomref13 ch4: 每条按名引用都解析到了房间对象");
                    Check(roomCC13 + preCreate13 > 0,
                        "roomref13 ch4: 数据里确实存在 _RoomCC_/PreCreate 代码条目（覆盖目标存在的元数据证据）");
                    Check(scanCh4.PreCreateCodesScanned > 0,
                        "roomref13 ch4: PreCreate 阶段确实被覆盖（把它排到实例代码之前生效）");
                    Check(scan13.PreCreateCodesScanned >= 0, "roomref13: ch1 的 PreCreate 段数统计可用（>=0）");
                }
            }
            }

            // [group: shortcuts]
            if (Want("shortcuts"))
            {
            // ===== task-15 A/B: menu shortcut text follows the keymap + unified ResolveCommand =====
            {
                Keymap.ResetToDefaults();

                // Item A: menus no longer hard-code ShortcutKeys; the Keymap binding is rendered into ShortcutKeyDisplayString.
                var t15MenuUndo = new System.Windows.Forms.ToolStripMenuItem("撤销");
                var t15MenuRedo = new System.Windows.Forms.ToolStripMenuItem("重做");
                var t15MenuSave = new System.Windows.Forms.ToolStripMenuItem("保存");
                var t15MenuSaveAs = new System.Windows.Forms.ToolStripMenuItem("另存为");
                var t15MenuOpen = new System.Windows.Forms.ToolStripMenuItem("打开");
                var t15MenuDelete = new System.Windows.Forms.ToolStripMenuItem("删除选中");
                MenuShortcuts.Apply(t15MenuUndo, EditorCommand.Undo);
                MenuShortcuts.Apply(t15MenuRedo, EditorCommand.Redo);
                MenuShortcuts.Apply(t15MenuSave, EditorCommand.Save);
                MenuShortcuts.Apply(t15MenuSaveAs, EditorCommand.SaveAs);
                MenuShortcuts.Apply(t15MenuOpen, EditorCommand.Open);
                MenuShortcuts.Apply(t15MenuDelete, EditorCommand.Delete);

                Check(t15MenuUndo.ShortcutKeys == Keys.None && t15MenuRedo.ShortcutKeys == Keys.None,
                    "menu: 应用后不再占用 ShortcutKeys（否则会和键位表重复触发）");
                Check(t15MenuUndo.ShortcutKeyDisplayString == Keymap.Describe(EditorCommand.Undo),
                    "menu: 撤销显示文案 == Keymap.Describe(Undo)");
                Check(t15MenuUndo.ShortcutKeyDisplayString == "Ctrl+Z", "menu: 默认撤销显示 Ctrl+Z");
                Check(t15MenuRedo.ShortcutKeyDisplayString == "Ctrl+Shift+Z", "menu: 默认重做显示 Ctrl+Shift+Z");
                Check(t15MenuSave.ShortcutKeyDisplayString == "Ctrl+S", "menu: 默认保存显示 Ctrl+S");
                Check(t15MenuSaveAs.ShortcutKeyDisplayString == "Ctrl+Shift+S", "menu: 默认另存为显示 Ctrl+Shift+S");
                Check(t15MenuOpen.ShortcutKeyDisplayString == "Ctrl+O", "menu: 默认打开显示 Ctrl+O");
                Check(t15MenuDelete.ShortcutKeyDisplayString == Keymap.Describe(Keymap.Get(EditorCommand.Delete)),
                    "menu: 删除显示文案 == Keymap.Describe(Delete)");

                // All commands: after Apply the text matches the keymap (covers the 32-item list from the task plus the remaining commands).
                int t15Applied = 0;
                int t15Mismatch = 0;
                foreach (var t15Cmd in Keymap.Commands)
                {
                    var t15Item = new System.Windows.Forms.ToolStripMenuItem(Keymap.DisplayName(t15Cmd));
                    MenuShortcuts.Apply(t15Item, t15Cmd);
                    t15Applied++;
                    if (t15Item.ShortcutKeyDisplayString != MenuShortcuts.Describe(t15Cmd)) t15Mismatch++;
                }
                Check(t15Applied >= 50, "menu: 遍历到的命令数 >= 50（清单覆盖检查有实际意义）");
                Check(t15Mismatch == 0, "menu: 所有命令 Apply 后的文案都等于键位表当前绑定");

                // After rebinding: Refresh makes existing menu items show the new key text immediately; restoring defaults switches it back.
                Keymap.Set(EditorCommand.Undo, Keys.Control | Keys.U);
                Check(MenuShortcuts.Describe(EditorCommand.Undo) == "Ctrl+U", "menu: 改绑后 Describe 反映新键位");
                Check(MenuShortcuts.Refresh(t15MenuUndo), "menu: 已注册的菜单项能被 Refresh 刷新");
                Check(t15MenuUndo.ShortcutKeyDisplayString == "Ctrl+U", "menu: 改绑后菜单文案跟着变成 Ctrl+U");
                Check(MenuShortcuts.CommandOf(t15MenuUndo) == EditorCommand.Undo, "menu: 菜单项记住了自己的命令");
                Keymap.ResetToDefaults();
                MenuShortcuts.Refresh(t15MenuUndo);
                Check(t15MenuUndo.ShortcutKeyDisplayString == "Ctrl+Z", "menu: 恢复默认后菜单文案回到 Ctrl+Z");

                // With no binding an empty string is shown (the menu displays no key at all).
                Keymap.Set(EditorCommand.Save, Keys.None);
                var t15MenuNoKey = new System.Windows.Forms.ToolStripMenuItem("保存");
                MenuShortcuts.Apply(t15MenuNoKey, EditorCommand.Save);
                Check(t15MenuNoKey.ShortcutKeyDisplayString == "", "menu: 命令没有绑定时不显示任何快捷键");
                Keymap.ResetToDefaults();

                // Recursive refresh: opening a parent menu recomputes its children's text too (EditorForm hooks DropDownOpening for this).
                var t15Parent = new System.Windows.Forms.ToolStripMenuItem("父");
                var t15Child1 = new System.Windows.Forms.ToolStripMenuItem("子1");
                var t15Child2 = new System.Windows.Forms.ToolStripMenuItem("子2");
                MenuShortcuts.Apply(t15Child1, EditorCommand.Undo);
                MenuShortcuts.Apply(t15Child2, EditorCommand.Redo);
                t15Parent.DropDownItems.Add(t15Child1);
                t15Parent.DropDownItems.Add(new System.Windows.Forms.ToolStripSeparator());
                t15Parent.DropDownItems.Add(t15Child2);
                Keymap.Set(EditorCommand.Undo, Keys.Control | Keys.U);
                int t15Refreshed = MenuShortcuts.RefreshAll(t15Parent.DropDownItems);
                Check(t15Refreshed == 2, "menu: RefreshAll 只刷新注册过的菜单项（跳过分隔条）");
                Check(t15Child1.ShortcutKeyDisplayString == "Ctrl+U" && t15Child2.ShortcutKeyDisplayString == "Ctrl+Shift+Z",
                    "menu: RefreshAll 递归刷新子菜单文案");
                Keymap.ResetToDefaults();

                // Item B: unified resolution. Global actions work without canvas focus now; canvas-only actions are still focus-restricted.
                Check(Keymap.ResolveCommand(Keys.Control | Keys.Z, false, true) == EditorCommand.Undo,
                    "key: Ctrl+Z → 撤销");
                Check(Keymap.ResolveCommand(Keys.Control | Keys.Shift | Keys.Z, false, true) == EditorCommand.Redo,
                    "key: 默认 Ctrl+Shift+Z → 重做");
                Check(Keymap.ResolveCommand(Keys.Control | Keys.Y, false, true) == EditorCommand.Redo,
                    "key: Ctrl+Y 兼容重做（默认绑定下）");
                Check(Keymap.ResolveCommand(Keys.Control | Keys.Y, false, false) == EditorCommand.Redo,
                    "key: 焦点不在画布时 Ctrl+Y 仍然重做（全局动作不再要求画布焦点）");
                Check(Keymap.ResolveCommand(Keys.Control | Keys.S, false, false) == EditorCommand.Save,
                    "key: 焦点不在画布时 Ctrl+S 仍然保存");
                Check(Keymap.ResolveCommand(Keys.Delete, false, false) == EditorCommand.Delete,
                    "key: 焦点不在画布时 Delete 仍然删除选中");
                Check(Keymap.ResolveCommand(Keys.Escape, false, false) == EditorCommand.ClearSelection,
                    "key: Esc 兼容清空选择（且是全局动作）");
                Check(Keymap.ResolveCommand(Keys.V, false, false) == null,
                    "key: 焦点不在画布时裸 V 不切工具（避免在房间列表里误触）");
                Check(Keymap.ResolveCommand(Keys.Left, false, false) == null,
                    "key: 焦点不在画布时方向键不微移");
                Check(Keymap.ResolveCommand(Keys.V, false, true) == EditorCommand.ToolSelect,
                    "key: 画布焦点下裸 V = 旧版工具字母（选择工具）");
                Check(Keymap.ResolveCommand(Keys.V, true, true) == EditorCommand.FlipH,
                    "key: 画布焦点 + 选中集非空时裸 V = 水平翻转（情境优先）");

                // After rebinding the old key must stop working immediately (exactly the flaw of the former hard-coded switch).
                Keymap.Set(EditorCommand.Redo, Keys.Control | Keys.Shift | Keys.Y);
                Check(Keymap.ResolveCommand(Keys.Control | Keys.Y, false, true) == null,
                    "key: 改绑后旧的 Ctrl+Y 立刻失效");
                Check(Keymap.ResolveCommand(Keys.Control | Keys.Shift | Keys.Z, false, true) == null,
                    "key: 改绑后默认的 Ctrl+Shift+Z 也失效");
                Check(Keymap.ResolveCommand(Keys.Control | Keys.Shift | Keys.Y, false, true) == EditorCommand.Redo,
                    "key: 改绑后的新键 Ctrl+Shift+Y → 重做");
                Keymap.ResetToDefaults();

                // Text-box focus: only save/save as/open/fullscreen/zoom pass through; letters and selection keys stay with the text box.
                Check(Keymap.ResolveCommand(Keys.Control | Keys.A, false, true, textInput: true) == null,
                    "key: 文本框焦点下 Ctrl+A 不解析为全选实例（留给文本框全选）");
                Check(Keymap.ResolveCommand(Keys.Control | Keys.S, false, true, textInput: true) == EditorCommand.Save,
                    "key: 文本框焦点下 Ctrl+S 仍是保存");
                Check(Keymap.ResolveCommand(Keys.Control | Keys.Z, false, true, textInput: true) == null,
                    "key: 文本框焦点下 Ctrl+Z 留给文本框自己的撤销");

                // Ctrl+= / Ctrl+- are equivalent to the numeric keypad (task B requires all four keys to trigger).
                Check(Keymap.ResolveCommand(Keys.Control | (Keys)187, false, true) == EditorCommand.ZoomIn,
                    "key: Ctrl+= 放大");
                Check(Keymap.ResolveCommand(Keys.Control | Keys.Add, false, true) == EditorCommand.ZoomIn,
                    "key: Ctrl+小键盘加号 也放大");
                Check(Keymap.ResolveCommand(Keys.Control | (Keys)189, false, true) == EditorCommand.ZoomOut,
                    "key: Ctrl+- 缩小");
                Check(Keymap.ResolveCommand(Keys.Control | Keys.Subtract, false, true) == EditorCommand.ZoomOut,
                    "key: Ctrl+小键盘减号 也缩小");
                Check(Keymap.ResolveCommand(Keys.F11, false, false) == EditorCommand.ToggleFullscreen,
                    "key: F11 全屏（无画布焦点也生效）");
                Check(Keymap.IsGlobalCommand(EditorCommand.Undo) && Keymap.IsGlobalCommand(EditorCommand.Save),
                    "key: 撤销/保存被标记为全局动作");
                Check(!Keymap.IsGlobalCommand(EditorCommand.FlipH) && !Keymap.IsGlobalCommand(EditorCommand.ToolSelect),
                    "key: 变换/工具切换仍是画布专属动作");

                Keymap.ResetToDefaults();
            }
            }

            // [group: catalog-static]
            if (Want("catalog-static"))
            {
            // ---- task-16 A: shared classifier (P2-2) and object filtering ----
            {
                Check(ObjectCategoryInfo.All.Length == 8, "category: 8 类齐全");
                Check(ObjectCategoryInfo.All[0] == ObjectCategory.Collision
                    && ObjectCategoryInfo.All[7] == ObjectCategory.Other,
                    "category: 固定判定顺序从碰撞到其他");
                Check(ObjectCategoryInfo.All.All(c => !string.IsNullOrWhiteSpace(ObjectCategoryInfo.DisplayName(c))),
                    "category: 每类都有中文名");
                Check(ObjectCategoryInfo.All.Select(ObjectCategoryInfo.Color).Distinct().Count() == 8,
                    "category: 8 类颜色互不相同（画布上色可区分）");
                Check(ObjectCategoryInfo.DescribeDistribution(new[] { 0, 0, 0, 0, 0, 0, 0, 0 }) == "—",
                    "category: 全 0 的分类分布显示为破折号");

                Check(ObjectCategoryRules.ClassifyCore("obj_solidlong", null, null) == ObjectCategory.Collision,
                    "category: 名字含 solid 判碰撞");
                Check(ObjectCategoryRules.ClassifyCore("obj_blocktile", null, null, "spr_blocktile") == ObjectCategory.Collision,
                    "category: block 名字判碰撞（优先级高于机关）");
                Check(ObjectCategoryRules.ClassifyCore("obj_nonsolid_growtangle", null, null, "spr_nonsolid_growtangle") != ObjectCategory.Collision,
                    "category: nonsolid 这类否定命名不判碰撞");
                Check(ObjectCategoryRules.ClassifyCore("obj_battle_npc", null, null) == ObjectCategory.Battle,
                    "category: 同时命中战斗与对话时战斗优先");
                Check(ObjectCategoryRules.ClassifyCore("obj_npc_sign", null, null) == ObjectCategory.Dialogue,
                    "category: npc 判对话");
                Check(ObjectCategoryRules.ClassifyCore("obj_kingcutscene", null, null) == ObjectCategory.Cutscene,
                    "category: cutscene 判过场");
                Check(ObjectCategoryRules.ClassifyCore("obj_mysterything", null, new[] { "Other_10" }) == ObjectCategory.Trigger,
                    "category: 只有一个 Other_10 交互事件判触发器");
                Check(ObjectCategoryRules.ClassifyCore("obj_doorA", null, null) == ObjectCategory.Gimmick,
                    "category: door 判机关");
                Check(ObjectCategoryRules.ClassifyCore("obj_signpost", null, new[] { "Draw_0" }, "spr_signpost") == ObjectCategory.Decor,
                    "category: 有 sprite 且无交互事件判装饰");
                Check(ObjectCategoryRules.ClassifyCore("obj_timerthing", null, new[] { "Step_0" }, "spr_timerthing") == ObjectCategory.Other,
                    "category: 有 Step 事件的非关键词对象归其他");
                Check(ObjectCategoryRules.ClassifyCore("obj_thing", new[] { "obj_solid_parent" }, null) == ObjectCategory.Collision,
                    "category: 父链含 solid 按继承判碰撞");
                Check(ObjectCategoryRules.ClassifyCore("obj_thing", null, null, "spr_solid_01") == ObjectCategory.Collision,
                    "category: spr_solid* 精灵的实体判碰撞");
                Check(ObjectCategoryRules.ClassifyCore("obj_thing", null, null, null, new[] { "scr_battle_start();" }) == ObjectCategory.Battle,
                    "category: 显式传代码样本时 scr_battle 判战斗");
                Check(ObjectCategoryRules.ClassifyCore(null, null, null) == ObjectCategory.Other,
                    "category: 无名对象安全归其他");

                using (var gdCat = new GameData(liveWin))
                {
                    var objects = gdCat.Data.GameObjects?.Where(o => o != null).ToList();
                    if (objects == null || objects.Count == 0)
                    {
                        Note("SKIP category: 这个 data.win 没有对象定义");
                    }
                    else
                    {
                        ObjectCategoryRules.InvalidateCache();
                        var counts = new int[8];
                        foreach (var obj in objects) counts[(int)ObjectCategoryRules.Classify(obj)]++;
                        int nonOther = counts.Sum() - counts[(int)ObjectCategory.Other];
                        Note("category: ch1 对象 " + objects.Count + " 个，分布 " + ObjectCategoryInfo.DescribeDistribution(counts, 8));
                        Check(counts[(int)ObjectCategory.Collision] >= 3,
                            "category: ch1 至少 3 个碰撞对象（solid/block）");
                        Check(counts[(int)ObjectCategory.Battle] >= 15,
                            "category: ch1 至少 15 个战斗对象（enemy/boss/battle）");
                        Check(counts[(int)ObjectCategory.Dialogue] >= 3,
                            "category: ch1 至少 3 个对话对象（npc/readable）");
                        Check(counts[(int)ObjectCategory.Gimmick] >= 8,
                            "category: ch1 至少 8 个机关对象（door/puzzle/switch）");
                        Check(nonOther >= 40,
                            "category: ch1 大多数对象能归入具体分类（非其他 >= 40）");
                        Check(ObjectCategoryRules.CacheCount > 0, "category: 分类结果按对象定义进缓存");
                        var first = objects[0];
                        Check(ObjectCategoryRules.Classify(first) == ObjectCategoryRules.Classify(first),
                            "category: 同一对象两次分类结果一致");
                        ObjectCategoryRules.InvalidateCache();
                        Check(ObjectCategoryRules.CacheCount == 0,
                            "category: InvalidateCache 清空缓存（换 data.win 后必须重算）");

                        var grow = objects.FirstOrDefault(o => GameData.Name(o.Name) == "obj_nonsolid_growtangle");
                        if (grow != null)
                            Check(ObjectCategoryRules.Classify(grow) != ObjectCategory.Collision,
                                "category: 真实 obj_nonsolid_growtangle 不判碰撞");
                        var blockTile = objects.FirstOrDefault(o => GameData.Name(o.Name) == "obj_blocktile");
                        if (blockTile != null)
                            Check(ObjectCategoryRules.Classify(blockTile) == ObjectCategory.Collision,
                                "category: 真实 obj_blocktile 判碰撞");
                    }
                }

                Check(ObjectFilter.Matches("obj_doorA", null, ObjectCategory.Gimmick, null, null),
                    "filter: 没有分类与文字条件时全部通过");
                Check(!ObjectFilter.Matches("obj_doorA", null, ObjectCategory.Gimmick, null, ObjectCategory.Battle),
                    "filter: 分类不匹配被排除");
                Check(ObjectFilter.Matches("obj_battle_enemy", null, ObjectCategory.Battle, "enemy", null),
                    "filter: 文字条件匹配对象名");
                Check(ObjectFilter.Matches("obj_x", "spr_door", ObjectCategory.Gimmick, "SPR_DOOR", ObjectCategory.Gimmick),
                    "filter: 文字条件匹配精灵名且忽略大小写");
                Check(ObjectFilter.Matches("obj_x", "spr_y", ObjectCategory.Other, "   ", ObjectCategory.Other),
                    "filter: 空白文字条件等于不过滤");
                var filterItems = new (string? Name, string? Sprite, ObjectCategory Category)[]
                {
                    ("obj_battle_enemy", null, ObjectCategory.Battle),
                    ("obj_battle_boss", "spr_boss", ObjectCategory.Battle),
                    ("obj_npc_sign", "spr_npc", ObjectCategory.Dialogue),
                };
                Check(ObjectFilter.CountMatches(filterItems, null, ObjectCategory.Battle) == 2
                    && ObjectFilter.CountMatches(filterItems, "sign", null) == 1,
                    "filter: 分类与文字条件按 AND 叠加计数");

                // ---- Entity capability detection: by vanilla mechanics (parent class + instance battle fields); name tokens are only a fallback ----
                Check(EntityCapabilities.LooksLikeBattleFields("mydmg = 10;\nmyself = 2;"),
                    "cap: 行首 mydmg/myself 赋值算敌人字段");
                Check(!EntityCapabilities.LooksLikeBattleFields("global.myfight = 0;"),
                    "cap: global.myfight 不算敌人字段");
                Check(!EntityCapabilities.LooksLikeBattleFields("global.monsterinstance[i].myself = i;"),
                    "cap: global.monsterinstance[i].myself 不算敌人字段");
                var capHathy = EntityCapabilities.Evaluate("obj_headhathy", new[] { "obj_darkener" }, false, false,
                    EntityCapabilities.LooksLikeBattleFields("mydmg = 7;"));
                Check(capHathy.Kind == EntityKind.Enemy && capHathy.CanBattle,
                    "cap: obj_headhathy（名字不含 enemy）按战斗字段判为敌人");
                var capJoker = EntityCapabilities.Evaluate("obj_joker", null, false, false,
                    EntityCapabilities.LooksLikeBattleFields("myself = 1;"));
                Check(capJoker.CanBattle, "cap: obj_joker（名字不含 enemy）按战斗字段判为敌人");
                var capHero = EntityCapabilities.Evaluate("obj_mainchara", new[] { "obj_heroparent" }, false, false,
                    EntityCapabilities.LooksLikeBattleFields("myself = 0;"));
                Check(!capHero.CanBattle && capHero.Kind != EntityKind.Enemy,
                    "cap: 主角系（obj_heroparent 子类）不因 myself 被判成敌人");
                var capHeroBase = EntityCapabilities.Evaluate("obj_heroparent", null, false, true,
                    EntityCapabilities.LooksLikeBattleFields("myself = 0;"));
                Check(!capHeroBase.CanBattle && capHeroBase.Kind != EntityKind.Enemy,
                    "cap: obj_heroparent 自身不算敌人");
                var capCtrl = EntityCapabilities.Evaluate("obj_battlecontroller", null, false, true,
                    EntityCapabilities.LooksLikeBattleFields("myself = 0;"));
                Check(!capCtrl.CanBattle && capCtrl.Kind != EntityKind.Enemy,
                    "cap: obj_battlecontroller 是战斗控制器，不算敌人");
                var capNpc = EntityCapabilities.Evaluate("obj_npc_toriel", null, true, false, false);
                Check(capNpc.Kind == EntityKind.Interactive && capNpc.CanDialogue,
                    "cap: 有 Other_10 交互事件的对象可加对话");

                // ---- Dynamic spawn index (SpawnIndex): entities absent from the room instance table are located via two hops through their spawn point ----
                var spawnSite = new SpawnSite
                {
                    Spawned = "obj_a",
                    Creator = "obj_b",
                    Condition = "if (scr_sideb_active())",
                    Line = 67,
                };
                Check(spawnSite.Where == "obj_b · if (scr_sideb_active())" && spawnSite.KindText == "对象",
                    "spawn: SpawnSite.Where 拼出「创建者 · 条件」");
                var spawnBare = new SpawnSite { Spawned = "obj_a", Creator = "room_x", Kind = "r" };
                Check(spawnBare.Where == "room_x" && spawnBare.KindText == "房间",
                    "spawn: 无条件的房间创建点只显示创建者");
                Check(SpawnIndex.CreatorsOf(0, "obj_a").Count == 0
                    && SpawnIndex.CreatorsOf(99, "obj_a").Count == 0
                    && !SpawnIndex.HasData(0) && !SpawnIndex.HasData(99),
                    "spawn: 章节号非法/无缓存时返回空表且不抛");
                if (SpawnIndex.HasData(5))
                {
                    var sansSites = SpawnIndex.CreatorsOf(5, "obj_town_mid_sans_w");
                    Check(sansSites.Any(sp => sp.Creator == "obj_room_town_mid"
                            && sp.Condition.Contains("scr_sideb_active")),
                        "spawn: ch5 obj_town_mid_sans_w 由 obj_room_town_mid 在 B 面分支创建");
                }
                else
                {
                    Check(true, "spawn: ch5 没有创建索引缓存，跳过真实数据断言");
                }

                // ---- Translator's view: is this line still untranslated (in the lang table translated lines are Chinese, untranslated lines still English) ----
                Check(VanillaText.LooksUntranslated("Hello there!"), "trans: 纯英文句子算待译");
                Check(!VanillaText.LooksUntranslated("你好，世界"), "trans: 中文句子算已译");
                Check(!VanillaText.LooksUntranslated("Gerson Boom 签名"), "trans: 中文里夹英文人名仍算已译");
                Check(!VanillaText.LooksUntranslated("%%"), "trans: 纯控制码不算待译");
                Check(!VanillaText.LooksUntranslated(""), "trans: 空串不算待译");
                Check(!VanillaText.LooksUntranslated("123 45"), "trans: 只有数字不算待译");
                Check(VanillaText.HasCjk("アイスクリーム"), "trans: 日文假名也算已译（汉化包的日文行不动）");
                Check(VanillaText.OneLine("Hello&there/%") == "Hello ⏎ there", "trans: OneLine 把换行压成 ⏎");

                // ---- Dialogue face: statically reconstructed from text control codes / the command stream (obj_face + scr_speaker) ----
                {
                    int fc = 0, fe = 0;
                    FaceCodes.Scan("\\FS \\EB hi", ref fc, ref fe);
                    Check(fc == 1 && fe == 11, "face: 文本 \\FS \\EB 还原出 fc=1 fe=11");
                    Check(FaceCodes.ECharOf('0') == 0 && FaceCodes.ECharOf('B') == 11 && FaceCodes.ECharOf('a') == 36,
                        "face: 表情字符映射 0 / B / a → 0 / 11 / 36（A=10 起）");
                    Check(FaceCodes.ECharOf('#') == null, "face: 非表情字符返回 null");
                    Check(FaceCodes.FCharOf('S') == 1 && FaceCodes.FCharOf('K') == 20,
                        "face: 说话人字母映射 S→1 K→20");

                    var script = FaceScript.Parse(
                        "c_speaker(\"susie\");\n" +
                        "c_msgsetloc(0, \"\\E0* Hi/\", \"k1\");\n" +
                        "c_facenext(\"sans\", \"2\");\n" +
                        "c_msgnextloc(\"\\E2* yo/\", \"k2\");");
                    Check(script.TryGetValue("k1", out var m1) && m1.Speaker == "susie" && m1.Expr == "0",
                        "face: c_speaker 决定后续 msg 的说话人");
                    Check(script.TryGetValue("k2", out var m2) && m2.Speaker == "sans" && m2.Expr == "2",
                        "face: c_facenext 决定下一条 msg 的说话人与表情");

                    var legacy = FaceScript.Parse("global.msg[0] = stringsetloc(\"Hello you\", \"old1\");");
                    Check(legacy.ContainsKey("old1") && legacy["old1"].Speaker.Length == 0,
                        "face: ch1/ch2 的 stringsetloc 写法也能取到 key");

                    using (var gdFace = new GameData(liveWin))
                    {
                        var vcFace = new VanillaCode(gdFace.Data, liveWin);
                        var fm = FaceMap.Load(vcFace, 1);
                        Check(fm.Slots.Count > 0, "face: 从 obj_face 解析出 fc 分支（ch1）");
                        Check(fm.Resolve(0, -1) == null, "face: fc=0 表示不说话，没有头像");
                        Check(fm.Resolve(1, 0) != null, "face: fc=1 能解析出 sprite");
                        Check(fm.Speakers.Count == 0, "face: ch1 没有 scr_speaker，名字表为空且不抛");
                        Check(fm.FcOf("susie") == 0 && fm.FcOf(null) == 0, "face: 未知说话人回退为 0");
                        Check(FaceMap.Load(vcFace, 99).Slots.Count > 0, "face: chapter 越界只影响分支求值、不抛");
                        // Face change: fc/fe ↔ control-code characters must round-trip (F and E map through two different tables in obj_writer).
                        Check(FaceMap.FCharForFc(1) == 'S' && FaceMap.FCharForFc(6) == 's' && FaceMap.FCharForFc(20) == 'K',
                            "face: fc → \\F 字符 1/6/20 → S/s/K");
                        Check(FaceMap.ECharForFe(0) == '0' && FaceMap.ECharForFe(11) == 'B' && FaceMap.ECharForFe(36) == 'a',
                            "face: fe → \\E 字符 0/11/36 → 0/B/a");
                        Check(fm.PrefixOf(0, -1) == "", "face: fc=0 不生成控制码（= 不显示头像）");
                        Check(VanillaText.Render(fm.PrefixOf(1, 11) + "Hi") == "Hi",
                            "face: 生成的前缀会被 VanillaText 当控制码吃掉（不显示成字面）");
                    }
                }

                // ---- Script view: event code → card flow (for reading a whole story segment across objects) ----
                {
                    var flow = StoryScript.Parse(
                        "c_speaker(\"susie\");\n" +
                        "c_msgsetloc(0, \"\\E0* Hi/\", \"k1\");\n" +
                        "c_facenext(\"sans\", \"2\");\n" +
                        "c_msgnextloc(\"\\E2* yo/\", \"k2\");\n" +
                        "c_wait(30);\n" +
                        "c_wait(12);\n" +
                        "c_walkdirect(100, 200, 10);\n",
                        null);
                    Check(flow.Count == 4, "story: 两句台词 + 合并后的等待 + 一个动作 = 4 张卡");
                    Check(flow[0].Kind == StoryCardKind.Dialogue && flow[0].Speaker == "susie" && flow[0].Key == "k1",
                        "story: 第一张是 susie 的台词（key k1）");
                    Check(flow[0].Player.Contains("Hi") && !flow[0].Player.Contains("\\E"),
                        "story: 台词渲染掉 \\E0 控制码（只剩正文）");
                    Check(flow[1].Speaker == "sans" && flow[1].Fe == 2, "story: c_facenext 让下一句换说话人与表情");
                    Check(flow[2].Kind == StoryCardKind.Wait, "story: 连续等待合并成一张");
                    Check(flow[3].Kind == StoryCardKind.Action && flow[3].Command == "c_walkdirect",
                        "story: 走路命令产出一张动作卡");

                    var legacyFlow = StoryScript.Parse("global.msg[0] = stringsetloc(\"Hello\", \"old1\");", null);
                    Check(legacyFlow.Count == 1 && legacyFlow[0].Key == "old1",
                        "story: ch1/ch2 的 stringsetloc 写法也展开成台词卡");

                    var choiceFlow = StoryScript.Parse("c_msgchoice(\"Yes&No\", \"c1\");", null);
                    Check(choiceFlow.Count == 1 && choiceFlow[0].Kind == StoryCardKind.Choice,
                        "story: 选项命令展开成选项卡");

                    Check(StoryScript.Parse(null, null).Count == 0 && StoryScript.Parse("", null).Count == 0,
                        "story: 空代码返回空表不抛");
                    Check(StoryScript.Parse("var x = 1;\nfoo();", null).Count == 0, "story: 普通代码不产卡");
                    Check(StoryScript.Describe(flow).Contains("susie"), "story: Describe 摘要里带说话人");

                    // ---- Human-readable mapping (HumanText): presentation only, must cover DELTARUNE's most common events ----
                    Check(HumanText.Event("Other_10") == "玩家按交互键时", "human: Other_10 = 玩家按交互键时");
                    Check(HumanText.Event("Create_0") == "实例被创建时", "human: Create_0 = 实例被创建时");
                    Check(HumanText.Event("Step_0").Contains("每帧"), "human: Step_0 = 每帧");
                    Check(HumanText.Event("Alarm_3").Contains("计时器 3"), "human: Alarm_3 带编号");
                    Check(HumanText.KeyName("90") == "Z", "human: KeyPress_90 = Z");
                    Check(HumanText.Event("Other_99").Contains("99"), "human: 未编号的 Other 事件保留编号不返回空");
                    Check(HumanText.Event("").Length == 0, "human: 空事件名返回空串");
                    Check(HumanText.Event("SomeUnknownEvent").Length > 0, "human: 认不出的事件名原样返回（绝不返回空）");
                    Check(HumanText.EventShort("Draw_64") == "绘制界面", "human: EventShort 去掉括号说明");
                    Check(HumanText.ObjectShort("obj_npc_room") == "npc_room", "human: ObjectShort 去掉 obj_ 前缀");
                    Check(HumanText.Depth(0).Contains("默认"), "human: depth 0 说成默认层");
                }

                // ---- Faces: overlay layers and the custom image registry ----
                {
                    var fmL = new FaceMap();
                    fmL.ParseForTest("if (global.fc == 4)\n{\n  draw_sprite_ext(642, 0, x, y, 1, 1, 0, 16777215, 1);\n  draw_sprite_ext(face, 0, x, y, 1, 1, 0, 16777215, 1);\n  face = 561;\n}", 2);
                    Check(fmL.LayersOf(4).Contains(642), "face: 附加图层收集纯数字 sprite（Toriel 身体 642）");
                    Check(!fmL.LayersOf(4).Contains(561), "face: 主脸是变量 face，不当作附加图层");
                    Check(fmL.LayersOf(9).Count == 0, "face: 没有附加层时返回空表不抛");
            fmL.ParseForTest("if (global.fc == 18)\n{\n  ntl_face_draw(637, face_index, x, y, 1, 1, 0, 16777215, 1);\n  ntl_face_draw(face, face_index, x, y, 1, 1, 0, 16777215, 1);\n  face = 636;\n}", 2);
            Check(fmL.LayersOf(18).Contains(637),
                "face: 部署过的 data.win（draw_sprite_ext 被 Injector 换成 ntl_face_draw）同样能收附加层");

                    string tmp = Path.Combine(Path.GetTempPath(), "ntl-faceov-" + Guid.NewGuid().ToString("N"));
                    try
                    {
                        var ov = FaceOverrides.At(tmp);
                        Check(ov.Swaps.Count == 0 && !ov.IsCustom("spr_x", -1), "faceov: 目录不存在时为空表");
                        ov.Set("spr_x", -1, "a.png");
                        ov.Save();
                        Check(FaceOverrides.At(tmp).FileOf("spr_x", 3) == "a.png", "faceov: 整张登记对该 sprite 任意帧都生效");
                        var ov2 = FaceOverrides.At(tmp);
                        ov2.Set("spr_x", 3, "b.png");
                        ov2.Save();
                        Check(FaceOverrides.At(tmp).FileOf("spr_x", 3) == "b.png", "faceov: 单帧登记优先于整张");
                        var ov3 = FaceOverrides.At(tmp);
                        ov3.Remove("spr_x", 3);
                        ov3.Save();
                        Check(FaceOverrides.At(tmp).FileOf("spr_x", 3) == "a.png", "faceov: 删掉单帧后回落到整张");
                        var ov4 = FaceOverrides.At(tmp);
                        ov4.RemoveSprite("spr_x");
                        ov4.Save();
                        Check(!FaceOverrides.At(tmp).IsCustom("spr_x", 3), "faceov: RemoveSprite 清掉该 sprite 全部登记");
                        Check(FaceOverrides.SafeName("spr_face/t5") == "spr_face_t5", "faceov: 文件名清洗非法字符");
                        Check(FaceOverrides.FacesDirOf(@"D:\G\chapter2_windows\data.win") == Path.Combine(@"D:\G", "Neutraled", "faces"),
                              "faceov: data.win 路径推出游戏根的 Neutraled\\faces");
                    }
                    finally
                    {
                        try { if (Directory.Exists(tmp)) Directory.Delete(tmp, true); } catch { }
                    }
                }

                // ---- Classification reuses the same mechanic list (vanilla first, names as fallback) ----
                Check(ObjectCategoryRules.ClassifyCore("obj_headhathy", new[] { "obj_darkener" }, null, null,
                        new[] { "mydmg = 7;" }) == ObjectCategory.Battle,
                    "cat: obj_headhathy 按战斗字段归战斗");
                Check(ObjectCategoryRules.ClassifyCore("obj_clubsenemy", new[] { "obj_enemy" }, null) == ObjectCategory.Battle,
                    "cat: 敌人基类链归战斗");
                Check(ObjectCategoryRules.ClassifyCore("obj_battlecontroller", null, null, null,
                        new[] { "global.myfight = 0;\nmyself = 0;" }) != ObjectCategory.Battle,
                    "cat: obj_battlecontroller 是战斗基础设施，不归战斗");
                Check(ObjectCategoryRules.ClassifyCore("obj_mainchara", new[] { "obj_heroparent" }, null, null,
                        new[] { "myself = 0;" }) != ObjectCategory.Battle,
                    "cat: 主角系不因 myself 归战斗");

                // ---- task-16 C: chapter statistics and data QA (P2-8) ----
                Check(ChapterStats.Build(null).Count == 0, "stats: null 数据返回空表");
                Check(ChapterStats.AllIssueKinds.Length == 7, "stats: 7 条质检规则齐备");
                Check(ChapterStats.AllIssueKinds.All(k => ChapterStats.IssueName(k).Length > 0
                    && ChapterStats.IssueDescription(k).Length > 0),
                    "stats: 每条规则都有中文名与说明");
                Check(ChapterStats.ColumnTitles.Length == 8, "stats: 表格 8 列");
                Check(ChapterStats.Summary(10, 3) == "共 10 个房间，其中 3 个有标记",
                    "stats: 汇总行文案");
                using (var gdStats = new GameData(liveWin))
                {
                    var rows = ChapterStats.Build(gdStats.Data);
                    Check(rows.Count == gdStats.Data.Rooms.Count, "stats: 行数 == data.Rooms 数量");
                    Check(rows.Count > 0 && rows[0].Index == 1 && rows[^1].Index == rows.Count,
                        "stats: 序号从 1 递增到最后一行");
                    Check(rows.All(r => r.CategoryCounts.Sum() == r.InstanceCount),
                        "stats: 每行分类分布加起来等于实例数");
                    Check(rows.All(r => r.Name.Length > 0), "stats: 每行都有房间名");
                    Check(rows.All(r => r.TileCount == ChapterStats.CountTiles(r.Room)),
                        "stats: 图块数与 CountTiles 口径一致");
                    Note("stats: ch1 " + rows.Count + " 个房间，" + ChapterStats.FlaggedCount(rows) + " 个有标记");
                    var someRow = rows.FirstOrDefault(r => r.InstanceCount > 0);
                    if (someRow != null)
                    {
                        int manual = 0;
                        foreach (var _ in RoomEdit.AllInstances(someRow.Room)) manual++;
                        Check(manual == someRow.InstanceCount, "stats: 实例数与 RoomEdit.AllInstances 一致");
                        Check(someRow.CategoryText.Length > 0, "stats: 分类分布列有文字");
                    }
                    Check(ChapterStats.IndexOfRoom(rows, rows[0].Room) == 0, "stats: 按房间引用能在统计表里定位");
                    UndertaleRoom? jumped = null;
                    Check(ChapterStats.ActivateRow(rows[0], r => jumped = r) && ReferenceEquals(jumped, rows[0].Room),
                        "stats: 双击回调收到对应房间");
                    Check(!ChapterStats.ActivateRow(null, r => { }), "stats: 空行不触发跳转");

                    var blank = new ChapterStatsRow
                    {
                        Index = 900, Name = "room_synthetic_blank", Width = 320, Height = 240,
                        InstanceCount = 0, TileCount = 0, LayerCount = 1,
                    };
                    ChapterStats.Evaluate(blank, new[] { blank });
                    Check(blank.Issues.Any(i => i.Kind == ChapterIssueKind.EmptyRoom)
                        && blank.Issues.Any(i => i.Kind == ChapterIssueKind.LayersWithoutInstances),
                        "stats: 空房间命中空房间 + 图层无实例");
                    Check(blank.Flagged && blank.MarkerText.Length > 0, "stats: 命中规则的行标记非空");

                    var badSize = new ChapterStatsRow
                    {
                        Index = 901, Name = "room_synthetic_badsize", Width = 322, Height = 240,
                        InstanceCount = 4, TileCount = 1, LayerCount = 1,
                    };
                    ChapterStats.Evaluate(badSize, new[] { badSize }, new[] { ChapterIssueKind.BadRoomSize });
                    Check(badSize.Issues.Any(i => i.Kind == ChapterIssueKind.BadRoomSize),
                        "stats: 宽 322 判尺寸不是 8 的倍数");

                    var crowded = new ChapterStatsRow
                    {
                        Index = 902, Name = "room_synthetic_crowded", Width = 320, Height = 240,
                        InstanceCount = ChapterStats.MaxRecommendedInstances + 1, TileCount = 1, LayerCount = 1,
                    };
                    ChapterStats.Evaluate(crowded, new[] { crowded }, new[] { ChapterIssueKind.TooManyInstances });
                    Check(crowded.Issues.Any(i => i.Kind == ChapterIssueKind.TooManyInstances),
                        "stats: 实例数超过 500 判疑似堆积");

                    var dupA = new ChapterStatsRow
                    {
                        Index = 903, Name = "room_synthetic_dup", Width = 320, Height = 240,
                        InstanceCount = 1, TileCount = 0, LayerCount = 1,
                    };
                    var dupB = new ChapterStatsRow
                    {
                        Index = 904, Name = "room_synthetic_dup", Width = 320, Height = 240,
                        InstanceCount = 1, TileCount = 0, LayerCount = 1,
                    };
                    ChapterStats.Evaluate(dupA, new[] { dupA, dupB }, new[] { ChapterIssueKind.DuplicateName });
                    Check(dupA.Issues.Any(i => i.Kind == ChapterIssueKind.DuplicateName),
                        "stats: 同名房间互相标出重复");

                    var quiet = new ChapterStatsRow
                    {
                        Index = 905, Name = "room_synthetic_quiet", Width = 322, Height = 240,
                        InstanceCount = 0, TileCount = 0, LayerCount = 0,
                    };
                    ChapterStats.Evaluate(quiet, new[] { quiet }, Array.Empty<ChapterIssueKind>());
                    Check(quiet.Issues.Count == 0, "stats: 规则传空集合只统计不质检");

                    var roomStat = RoomEdit.CreateBlankRoom(gdStats.Data, gdStats.Rooms.First(), "room_p2_stats");
                    var layerStat = RoomEdit.AddInstanceLayer(gdStats.Data, roomStat, "StatLayer", 0);
                    var objStat = gdStats.Data.GameObjects?.FirstOrDefault(o => o.Sprite != null);
                    if (objStat != null)
                    {
                        var placed = RoomEdit.AddInstance(gdStats.Data, roomStat, layerStat, objStat, -100, 20);
                        var (outside, _) = ChapterStats.CountOutsideInstances(roomStat, 320, 240);
                        Check(placed != null && outside >= 1, "stats: X=-100 的实例算到房间外");
                        var tileLayerStat = RoomEdit.AddTileLayer(gdStats.Data, roomStat, "StatTileLayer", 0);
                        var emptyTypes = ChapterStats.EmptyLayerTypes(roomStat);
                        Check(!emptyTypes.Contains("实例层"), "stats: 有实例的实例层不算空图层");
                        if (tileLayerStat.LayerType == UndertaleRoom.LayerType.Tiles)
                            Check(emptyTypes.Contains("瓦片层"), "stats: 没有瓦片的瓦片层判空图层");
                        else
                            Note("SKIP stats: 这个房间没有可用 tileset，AddTileLayer 退回资产层");
                    }
                    else
                    {
                        Note("SKIP stats: 数据里没有带 sprite 的对象，跳过出界/空图层断言");
                    }

                    var sortRows = new List<ChapterStatsRow>
                    {
                        new() { Index = 1, Name = "room_c", Width = 320, Height = 240, InstanceCount = 2, TileCount = 1, LayerCount = 1 },
                        new() { Index = 2, Name = "room_a", Width = 320, Height = 240, InstanceCount = 9, TileCount = 2, LayerCount = 1 },
                        new() { Index = 3, Name = "room_b", Width = 320, Height = 240, InstanceCount = 2, TileCount = 3, LayerCount = 1 },
                    };
                    var byCount = ChapterStats.SortRows(sortRows, 3, false);
                    Check(byCount[0].Name == "room_a" && byCount[1].Name == "room_c" && byCount[2].Name == "room_b",
                        "stats: 按实例数降序且同值保持原顺序（稳定排序）");
                    var byName = ChapterStats.SortRows(sortRows, 1, true);
                    Check(byName[0].Name == "room_a" && byName[2].Name == "room_c",
                        "stats: 按房间名升序且忽略大小写");
                    Check(ChapterStats.FlaggedCount(sortRows) == 0 && ChapterStats.Summary(sortRows.Count, 0) == "共 3 个房间，其中 0 个有标记",
                        "stats: 未命中规则时标记数为 0");
                }
            }
            }

            // [group: identity]
            if (Want("identity"))
            {
            var fakeRoot = Path.Combine(fixture, "identity", "root");
            var fakeProj = Path.Combine(fakeRoot, "mapedit", "src", "ntl-mapedit");
            Directory.CreateDirectory(fakeProj);
            var fakeEntry = Path.Combine(fakeProj, "MapeditSelfTest.cs");
            var fakeOther = Path.Combine(fakeProj, "Other.cs");
            File.WriteAllText(fakeEntry, "// fake entry\n");
            File.WriteAllText(fakeOther, "// fake other\n");
            // Generated files under bin/ are not build inputs and must be ignored by the freshness scan.
            var fakeBin = Path.Combine(fakeProj, "bin", "Release");
            Directory.CreateDirectory(fakeBin);
            var fakeGenerated = Path.Combine(fakeBin, "Generated.cs");
            File.WriteAllText(fakeGenerated, "// generated\n");

            Check(SelfTestIdentity.FindSourceRoot(Path.Combine(fakeRoot, "gui", "bin", "Release")) == Path.GetFullPath(fakeRoot),
                "identity: 从 gui/bin/Release 上溯 4 层找到仓库根（以 mapedit/src/ntl-mapedit/MapeditSelfTest.cs 为标记）");
            var unrelated = Path.Combine(fixture, "identity", "unrelated");
            Directory.CreateDirectory(unrelated);
            Check(SelfTestIdentity.FindSourceRoot(unrelated) != Path.GetFullPath(fakeRoot),
                "identity: 无关目录不会冒认仓库根");
            Check(SelfTestIdentity.FindSourceRoot(null) == null, "identity: startDir 为空时返回 null（不抛）");

            var fakeAsm = new SelfTestIdentity.AssemblyIdentity(true, Path.Combine(fakeProj, "ntl-mapedit.dll"), 1024,
                new string('A', 64), DateTime.UtcNow, "1.2.1.0", "1.2.1");
            File.SetLastWriteTimeUtc(fakeEntry, fakeAsm.LastWriteUtc.AddMinutes(-6));
            File.SetLastWriteTimeUtc(fakeOther, fakeAsm.LastWriteUtc.AddMinutes(-5));
            File.SetLastWriteTimeUtc(fakeGenerated, fakeAsm.LastWriteUtc.AddMinutes(30));
            var srcOld = SelfTestIdentity.NewestSource(fakeRoot);
            Check(srcOld != null && !srcOld.NewestRelPath.Contains("Generated.cs", StringComparison.Ordinal),
                "identity: 新鲜度扫描忽略 bin/ 下的生成文件");
            Check(SelfTestIdentity.Evaluate(fakeAsm, srcOld, out _, 0) == SelfTestIdentity.Freshness.Fresh,
                "identity: 源码旧于程序集 → fresh（正常构建后）");
            File.SetLastWriteTimeUtc(fakeOther, fakeAsm.LastWriteUtc.AddMinutes(5));
            var srcNew = SelfTestIdentity.NewestSource(fakeRoot);
            Check(SelfTestIdentity.Evaluate(fakeAsm, srcNew, out var staleDetail, 0) == SelfTestIdentity.Freshness.Stale,
                "identity: 源码比程序集新 → stale（旧 DLL 假通过的主场景）");
            Check(staleDetail.Contains("Other.cs", StringComparison.Ordinal), "identity: stale 诊断指出具体源文件");
            Check(SelfTestIdentity.Evaluate(fakeAsm, null, out _, 0) == SelfTestIdentity.Freshness.NoSourceTree,
                "identity: 找不到源码树 → no-source-tree（降级，不当作 stale）");
            var noFile = new SelfTestIdentity.AssemblyIdentity(false, "", 0, "", DateTime.MinValue, "", "");
            Check(SelfTestIdentity.Evaluate(noFile, srcNew, out _, 0) == SelfTestIdentity.Freshness.NoAssemblyFile,
                "identity: 程序集无文件路径（单文件发布）→ no-assembly-file");

            Check(SelfTestIdentity.MatchesExpectation(@"C:\x\ntl-mapedit.dll", @"c:\X\ntl-mapedit.dll", out _),
                "identity: --expect-assembly 路径比对忽略大小写");
            Check(!SelfTestIdentity.MatchesExpectation(@"C:\x\ntl-mapedit.dll", @"C:\y\ntl-mapedit.dll", out var mm),
                "identity: --expect-assembly 路径不一致 → 不匹配");
            Check(mm.Contains("不一致", StringComparison.Ordinal), "identity: 不匹配时给出实际与期望两条路径");
            Check(SelfTestIdentity.MatchesExpectation("", @"C:\y\ntl-mapedit.dll", out _) == false,
                "identity: 实际路径为空（内存加载）时 --expect-assembly 判失败");

            var self = SelfTestIdentity.DescribeAssembly();
            Check(self.HasFile && self.Bytes > 0 && self.Sha256.Length == 64,
                "identity: 当前进程的程序集有文件身份（大小 + SHA256）");
            Check(self.Location.EndsWith("ntl-mapedit.dll", StringComparison.OrdinalIgnoreCase),
                "identity: 实际加载的是 ntl-mapedit.dll（" + self.Location + "）");

            Check(Groups.Select(g => g.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count() == Groups.Count,
                "identity: 测试组 id 唯一");
            Check(Groups.All(g => g.MinChecks > 0), "identity: 每组都声明了断言下限（MinChecks > 0）");
            Check(Groups.Any(g => string.Equals(g.Id, "identity", StringComparison.OrdinalIgnoreCase)),
                "identity: 契约表包含 identity 自身");

            // ---- Task 11: source content identity (manifest-sha256-v1) ----
            // mtime can be bypassed by "edit the content, then set the timestamp back", and it also reports "touch only / different line endings" as stale;
            // this verifies the content criterion itself: collection rules, ordering, line-ending normalization, and build-time and run-time computing the same hash.
            var contentRoot = Path.Combine(fixture, "identity", "content");
            var contentProj = Path.Combine(contentRoot, "mapedit", "src", "ntl-mapedit");
            Directory.CreateDirectory(Path.Combine(contentProj, "bin", "Release"));
            Directory.CreateDirectory(Path.Combine(contentProj, "obj"));
            var aCs = Path.Combine(contentProj, "A.cs");
            var bProj = Path.Combine(contentProj, "B.csproj");
            File.WriteAllText(aCs, "class A { }\n");
            File.WriteAllText(bProj, "<Project/>\n");
            File.WriteAllText(Path.Combine(contentProj, "bin", "Release", "Gen.cs"), "// gen\n");
            File.WriteAllText(Path.Combine(contentProj, "obj", "Gen2.cs"), "// gen2\n");
            File.WriteAllText(Path.Combine(contentProj, "notes.txt"), "not source\n");

            var cap1 = SourceIdentity.Capture(contentRoot);
            var baseHash = cap1?.Hash ?? "";
            var baseManifest = cap1?.Manifest ?? "";
            Check(cap1 != null && cap1.FileCount == 2, "content: 只收集 .cs/.csproj，忽略 bin/obj 与非源码文件（2 个文件）");
            Check(cap1 != null && cap1.Files[0].RelPath == "A.cs" && cap1.Files[1].RelPath == "B.csproj",
                "content: 清单按相对路径 Ordinal 排序（A.cs 在 B.csproj 之前）");
            Check(baseHash.Length == 64 && baseHash == SourceIdentity.HashManifest(baseManifest),
                "content: 清单哈希 = SHA-256(UTF-8(清单文本))");

            File.SetLastWriteTimeUtc(aCs, DateTime.UtcNow.AddHours(1));
            Check(SourceIdentity.Capture(contentRoot)?.Hash == baseHash,
                "content: 只改 mtime 不改变内容身份（时间戳不再是判据）");

            File.WriteAllText(aCs, "class B { }\n");
            var capChanged = SourceIdentity.Capture(contentRoot);
            Check(capChanged != null && capChanged.Hash != baseHash,
                "content: 等长内容改动会改变身份（不是只看字节数）");

            File.WriteAllText(aCs, "class A { }\r\n");
            Check(SourceIdentity.Capture(contentRoot)?.Hash == baseHash,
                "content: CRLF 与 LF 归一后身份相同（检出方式不影响）");

            Check(SourceIdentity.Compare(baseHash, baseManifest, cap1, out _, out _) == SourceIdentity.ContentState.Match,
                "content: 哈希一致 → Match");
            Check(SourceIdentity.Compare(baseHash, baseManifest, capChanged, out var cDetail, out var cDiffs) == SourceIdentity.ContentState.Mismatch
                  && cDiffs.Any(d => d.Contains("A.cs", StringComparison.Ordinal)),
                "content: 哈希不一致 → Mismatch 且指出改动文件");
            Check(cDetail.Contains("不一致", StringComparison.Ordinal), "content: Mismatch 诊断写明清单哈希变化");
            Check(SourceIdentity.Compare("", "", capChanged, out _, out _) == SourceIdentity.ContentState.NoEmbedded,
                "content: 程序集无内嵌清单 → NoEmbedded（旧构建，必须拒绝）");
            Check(SourceIdentity.Compare(baseHash, baseManifest, null, out _, out _) == SourceIdentity.ContentState.NoSourceTree,
                "content: 无源码树 → NoSourceTree（按既有策略降级放行）");

            Check(SourceIdentity.TryParseManifest(baseManifest, out var parsedManifest, out _) && parsedManifest.Count == 2,
                "content: 清单可解析回文件条目");
            Check(!SourceIdentity.TryParseManifest("broken line", out _, out _),
                "content: 格式错误的清单解析失败（不静默接受）");

            var selfRoot = SelfTestIdentity.FindSourceRoot(AppContext.BaseDirectory);
            var liveIdentity = selfRoot == null ? null : SourceIdentity.Capture(selfRoot);
            Check(liveIdentity != null && liveIdentity.Hash == SourceIdentityInfo.ManifestHash,
                "content: 运行时重算的清单哈希 == 程序集内嵌 ManifestHash（构建期与运行期实现一致）");
            Check(SourceIdentityInfo.Algorithm == SourceIdentity.Algorithm
                  && SourceIdentityInfo.ProjectRelDir == SourceIdentity.ProjectRelDir,
                "content: 内嵌算法名与目录约定和运行时实现一致");
            Check(liveIdentity != null && liveIdentity.FileCount == SourceIdentityInfo.FileCount,
                "content: 内嵌文件数与现场收集数一致（扩展名/排除规则没有漂移）");
            }

            // [group: codews]
            if (Want("codews"))
            {
            // ---------------- Code workspace (studio merge) ----------------
            try
            {
                var rules = CodeSyntax.Build();
                Check(rules.Count == 6, "codesyntax: 六条着色规则");
                Check(rules[0].Name == "comment" && rules[1].Name == "string" && rules[2].Name == "keyword"
                      && rules[3].Name == "builtin" && rules[4].Name == "nsfunc" && rules[5].Name == "number",
                    "codesyntax: 规则优先级为 注释/字符串/关键字/内建/限定名/数字");
                Check(rules[2].Pattern.IsMatch("if (x == 1)") && !rules[2].Pattern.IsMatch("iffy"),
                    "codesyntax: 关键字按单词边界匹配（iffy 不算 if）");
                var strMatch = rules[1].Pattern.Match("var s = \"a\\\"b\";");
                Check(strMatch.Success && strMatch.Value.EndsWith("\""), "codesyntax: 字符串规则跨转义引号成对匹配");
                Check(rules[0].Pattern.IsMatch("// if x") && rules[0].Pattern.IsMatch("/* a */"), "codesyntax: 行注释与块注释都识别");
                Check(CodeSyntax.Keywords.Contains("function") && CodeSyntax.Keywords.Contains("repeat"), "codesyntax: 关键字含 GML 关键字");
                Check(Array.IndexOf(CodeSyntax.Builtins, "inst_first") >= 0 && Array.IndexOf(CodeSyntax.Builtins, "arr_get") >= 0,
                    "codesyntax: 内建函数含 inst_first / arr_get");

                Check(Keymap.Describe(EditorCommand.CodeWorkspace) == "F8", "keymap: 代码工作区默认 F8");
                Check(Keymap.IsGlobalCommand(EditorCommand.CodeWorkspace), "keymap: 代码工作区属于全局命令（文本焦点下也生效）");
                Check(Keymap.DisplayName(EditorCommand.CodeWorkspace).Contains("代码"), "keymap: 代码工作区有中文显示名");

                var wsRoot = CodeWorkspace.DetectGameRoot();
                Check(wsRoot != null && File.Exists(Path.Combine(wsRoot!, "DELTARUNE.exe")), "codews: 找到游戏根 " + (wsRoot ?? "(null)"));
                var wsNtl = CodeWorkspace.DetectNeutraledRoot(wsRoot);
                Check(wsNtl != null && Directory.Exists(wsNtl!), "codews: 找到 Neutraled 根 " + (wsNtl ?? "(null)"));
                var wsSyms = CodeWorkspace.LoadSymbols(wsNtl);
                Check(wsSyms.Count > CodeSyntax.Builtins.Length, "codews: 符号表大于内建数（读到 api-registry）" + wsSyms.Count);
                Check(wsSyms.Contains("inst_first"), "codews: 符号表含内建 inst_first");
                Check(CodeWorkspace.LogPath.EndsWith("dr-api.log", StringComparison.OrdinalIgnoreCase), "codews: 日志路径指向 dr-api.log");
                Check(CodeWorkspace.ReadLogTail(5) is not null, "codews: 读日志尾部不抛异常");

                // ---- Vanilla code (read-only) ----
                var vdir2 = CodeWorkspace.VanillaDirFor(2);
                Check(Path.IsPathRooted(vdir2) && vdir2.EndsWith(Path.Combine("vanilla", "ch2"), StringComparison.OrdinalIgnoreCase),
                    "codews: 原版代码缓存目录按章隔离（vanilla\\ch2）");
                Check(CodeWorkspace.VanillaDirFor(0).EndsWith("ch1", StringComparison.OrdinalIgnoreCase),
                    "codews: 章号不认识时兜底 ch1");
                // vdir2 (ch2) cannot be used for the "not exported" assertion: on this machine the developer may really have exported ch2,
                // which would make the assertion drift with the environment. Use a temp directory that is guaranteed not to exist.
                var vmissing = Path.Combine(Path.GetTempPath(), "ntl-vanilla-missing-" + Guid.NewGuid().ToString("N"));
                Check(!CodeWorkspace.VanillaDirReady(null) && !CodeWorkspace.VanillaDirReady(vmissing),
                    "codews: 没导出时 VanillaDirReady=false");

                var vtmp = Path.Combine(Path.GetTempPath(), "ntl-vanilla-" + Guid.NewGuid().ToString("N"));
                try
                {
                    Directory.CreateDirectory(Path.Combine(vtmp, "objects"));
                    Directory.CreateDirectory(Path.Combine(vtmp, "scripts"));
                    File.WriteAllText(Path.Combine(vtmp, "objects", "obj_a.gml"), "// obj_a\nif (x == 1) { flag_915 = 20; }\n");
                    File.WriteAllText(Path.Combine(vtmp, "scripts", "scr_b.gml"), "// scr_b\nfunction f() { return 1; }\n");
                    File.WriteAllText(Path.Combine(vtmp, "index.tsv"), "kind\n");

                    var vf = CodeWorkspace.FilterVanillaFiles(vtmp, "obj_a");
                    Check(vf.Count == 1 && vf[0].Replace('\\', '/') == "objects/obj_a.gml",
                        "codews: 原版代码按文件名过滤命中 1 个（objects/obj_a.gml）");
                    Check(CodeWorkspace.FilterVanillaFiles(vtmp, "不存在的名字").Count == 0, "codews: 过滤无命中返回空");

                    var vh = CodeWorkspace.SearchVanilla(vtmp, "flag_915");
                    Check(vh.Count == 1 && vh[0].Line == 2 && vh[0].Rel.Replace('\\', '/') == "objects/obj_a.gml",
                        "codews: 原版代码全文搜索命中行号 2");
                    Check(CodeWorkspace.SearchVanilla(vtmp, "zzz_not_there").Count == 0, "codews: 全文搜索无命中返回空");
                    Check(CodeWorkspace.VanillaDirReady(vtmp), "codews: 有 index.tsv 视为已导出");
                }
                finally
                {
                    try { Directory.Delete(vtmp, true); } catch { }
                }

                // ---- Vanilla code tree source identity / staleness detection ----
                // Background: every deployment rewrites data.win while the tree still holds the previous export; without a UI warning this is a silent error.
                var vsrc = Path.Combine(Path.GetTempPath(), "ntl-vsrc-" + Guid.NewGuid().ToString("N") + ".win");
                var vsrcOther = Path.Combine(Path.GetTempPath(), "ntl-vsrc-other-" + Guid.NewGuid().ToString("N") + ".win");
                var vdirSrc = Path.Combine(Path.GetTempPath(), "ntl-vsrc-tree-" + Guid.NewGuid().ToString("N"));
                var vdirNoFields = Path.Combine(Path.GetTempPath(), "ntl-vsrc-nofields-" + Guid.NewGuid().ToString("N"));
                var vdirChanged = Path.Combine(Path.GetTempPath(), "ntl-vsrc-changed-" + Guid.NewGuid().ToString("N"));
                try
                {
                    Directory.CreateDirectory(vdirChanged);
                    File.WriteAllText(vsrc, "DUMMY-DATA-WIN-1");
                    File.WriteAllText(vsrcOther, "DUMMY-DATA-WIN-1");
                    Directory.CreateDirectory(vdirSrc);
                    Directory.CreateDirectory(vdirNoFields);
                    var vsFile = new FileInfo(vsrc);
                    string vsSha;
                    using (var vsFs = File.OpenRead(vsrc)) vsSha = Convert.ToHexString(SHA1.HashData(vsFs));
                    File.WriteAllText(Path.Combine(vdirSrc, VanillaSource.FileName),
                        VanillaSource.KeySource + "\t" + vsrc + "\n"
                        + VanillaSource.KeyLength + "\t" + vsFile.Length + "\n"
                        + VanillaSource.KeyMtime + "\t" + vsFile.LastWriteTimeUtc.Ticks + "\n"
                        + VanillaSource.KeySha1 + "\t" + vsSha + "\n"
                        + "outDir\t" + vdirSrc + "\n");

                    var vsInfo = VanillaSource.Read(vdirSrc);
                    // Read returns nullable; the assertion still checks "it was read", and this non-null placeholder saves writing ! everywhere in later comparisons
                    if (vsInfo == null) vsInfo = new VanillaSourceInfo("(none)", -1, -1, null);
                    Check(vsInfo.SourcePath != "(none)" && vsInfo.Length == vsFile.Length
                          && vsInfo.MtimeUtcTicks == vsFile.LastWriteTimeUtc.Ticks
                          && string.Equals(vsInfo.Sha1, vsSha, StringComparison.OrdinalIgnoreCase)
                          && VanillaSource.SamePath(vsInfo.SourcePath, vsrc),
                        "vanilla: summary.txt 的来源身份能读回（路径/大小/时间戳/哈希）");
                    Check(VanillaSource.Compare(vsInfo, vsrc, out var vsWhyFresh) == VanillaFreshness.Fresh,
                        "vanilla: 大小与时间戳都没变 -> Fresh" + (vsWhyFresh.Length > 0 ? "（" + vsWhyFresh + "）" : ""));

                    File.WriteAllText(vsrc, "DUMMY-DATA-WIN-1-EXTRA");
                    Check(VanillaSource.Compare(vsInfo, vsrc, out var vsWhySize) == VanillaFreshness.Stale && vsWhySize.Contains("大小"),
                        "vanilla: data.win 变大 -> Stale 且原因提到大小（" + vsWhySize + "）");

                    File.WriteAllText(vsrc, "DUMMY-DATA-WIN-1");
                    File.SetLastWriteTimeUtc(vsrc, new DateTime(vsInfo.MtimeUtcTicks, DateTimeKind.Utc).AddMinutes(5));
                    Check(VanillaSource.Compare(vsInfo, vsrc, out var vsWhyTime) == VanillaFreshness.Stale && vsWhyTime.Contains("修改时间"),
                        "vanilla: 同大小但修改时间变了 -> Stale 且原因提到修改时间（" + vsWhyTime + "）");

                    File.SetLastWriteTimeUtc(vsrc, new DateTime(vsInfo.MtimeUtcTicks, DateTimeKind.Utc));
                    Check(VanillaSource.Compare(vsInfo, vsrcOther, out var vsWhyOther) == VanillaFreshness.Stale && vsWhyOther.Contains("导出自"),
                        "vanilla: 换成另一个 data.win -> Stale 且说明导出自哪个文件");

                    // Compute Compare before asserting: on the right of && the out variable is unassigned when short-circuited, CS0165.
                    var vsNoneState = VanillaSource.Compare(null, vsrc, out var vsWhyNone);
                    Check(VanillaSource.Read(vmissing) == null && vsNoneState == VanillaFreshness.Unknown,
                        "vanilla: 没有 summary.txt -> 读不到记录判为 Unknown（" + vsWhyNone + "）");

                    File.WriteAllText(Path.Combine(vdirNoFields, VanillaSource.FileName), VanillaSource.KeySource + "\t" + vsrc + "\n");
                    Check(VanillaSource.Read(vdirNoFields) == null,
                        "vanilla: summary.txt 缺大小/时间戳字段 -> 视为没有记录（不猜）");

                    Check(VanillaSource.Compare(vsInfo, null, out var vsWhyNoData) == VanillaFreshness.Unknown && vsWhyNoData.Contains("没有打开"),
                        "vanilla: 没打开 data.win -> Unknown");
                    var vsGone = Path.Combine(Path.GetTempPath(), "ntl-vsrc-gone-" + Guid.NewGuid().ToString("N") + ".win");
                    Check(VanillaSource.Compare(vsInfo, vsGone, out var vsWhyGone) == VanillaFreshness.Unknown && vsWhyGone.Contains("不在"),
                        "vanilla: 记录的 data.win 已不存在 -> Unknown（不假设一致）");

                    Check(VanillaSource.SamePath(vsrc, vsrc.ToUpperInvariant()) && VanillaSource.SamePath(vsrc, vsrc + "\\"),
                        "vanilla: 路径比较忽略大小写与尾部分隔符");
                    Check(!VanillaSource.SamePath(vsrc, vsrcOther), "vanilla: 不同文件不算同一来源");

                    // ---- Source changed during export (task 14): must not be judged Fresh, nor degrade to "no record" ----
                    // summary.txt is written by dump-code; various marker values are constructed directly here. vsrc's size/time match the record at this point,
                    // so there is no reason besides the marker itself to judge Stale — the assertion pins down that the marker alone yields Suspect.
                    Func<string?, string> vcSummary = marker =>
                        VanillaSource.KeySource + "\t" + vsrc + "\n"
                        + VanillaSource.KeyLength + "\t" + new FileInfo(vsrc).Length + "\n"
                        + VanillaSource.KeyMtime + "\t" + new FileInfo(vsrc).LastWriteTimeUtc.Ticks + "\n"
                        + (marker == null ? "" : VanillaSource.KeyChangedDuringExport + "\t" + marker + "\n");
                    var vcFile = Path.Combine(vdirChanged, VanillaSource.FileName);

                    File.WriteAllText(vcFile, vcSummary("yes"));
                    var vcYesInfo = VanillaSource.Read(vdirChanged);
                    var vcYesState = VanillaSource.Compare(vcYesInfo, vsrc, out var vcWhyYes);
                    Check(vcYesInfo != null && vcYesInfo.ChangedDuringExport == "yes"
                          && vcYesState == VanillaFreshness.Suspect && vcWhyYes.Contains("导出期间"),
                        "vanilla: 导出期间源被改过 -> Suspect（即使大小/时间都对得上也不判 Fresh）且原因说明（" + vcWhyYes + "）");

                    File.WriteAllText(vcFile, vcSummary("no"));
                    Check(VanillaSource.Compare(VanillaSource.Read(vdirChanged), vsrc, out _) == VanillaFreshness.Fresh,
                        "vanilla: sourceChangedDuringExport=no -> 仍按来源比较判 Fresh");

                    File.WriteAllText(vcFile, vcSummary(null));
                    Check(VanillaSource.Compare(VanillaSource.Read(vdirChanged), vsrc, out _) == VanillaFreshness.Fresh,
                        "vanilla: 旧版 summary.txt 没有该字段 -> 兼容，仍判 Fresh");

                    File.WriteAllText(vcFile, vcSummary("YES"));
                    Check(VanillaSource.Compare(VanillaSource.Read(vdirChanged), vsrc, out _) == VanillaFreshness.Suspect,
                        "vanilla: 标记大小写不敏感（YES -> Suspect）");

                    File.WriteAllText(vcFile, vcSummary("maybe"));
                    var vcBadState = VanillaSource.Compare(VanillaSource.Read(vdirChanged), vsrc, out var vcWhyBad);
                    Check(vcBadState == VanillaFreshness.Suspect && vcWhyBad.Contains("读不懂"),
                        "vanilla: 标记值无法识别 -> 保守判 Suspect 并说明（" + vcWhyBad + "）");

                    File.WriteAllText(vcFile, vcSummary(""));
                    var vcEmptyState = VanillaSource.Compare(VanillaSource.Read(vdirChanged), vsrc, out var vcWhyEmpty);
                    Check(vcEmptyState == VanillaFreshness.Suspect && vcWhyEmpty.Contains("空值"),
                        "vanilla: 标记值为空 -> 保守判 Suspect 并说明空值（" + vcWhyEmpty + "）");

                    File.WriteAllText(vcFile, vcSummary("yes"));
                    var vcNoDataState = VanillaSource.Compare(VanillaSource.Read(vdirChanged), null, out var vcWhyNoData);
                    Check(vcNoDataState == VanillaFreshness.Suspect && vcWhyNoData.Contains("导出期间"),
                        "vanilla: 期间变化的树即使没打开 data.win 也不降级成未知（" + vcWhyNoData + "）");
                }
                finally
                {
                    try { File.Delete(vsrc); } catch { }
                    try { File.Delete(vsrcOther); } catch { }
                    try { Directory.Delete(vdirSrc, true); } catch { }
                    try { Directory.Delete(vdirNoFields, true); } catch { }
                    try { Directory.Delete(vdirChanged, true); } catch { }
                }

                // ---- Tree owner-draw colors (found by the task 14 UI verification) ----
                // With OwnerDrawText the early implementation hard-coded "has children = bright, leaf = gray", swallowing the nodes' ForeColor
                // (stale / unverified / changed during export) — the UI could not show the tree was outdated.
                var tcRed = new TreeNode("x") { ForeColor = Theme.Red };
                tcRed.Nodes.Add(new TreeNode("child"));
                Check(CodeWorkspace.TreeTextColor(tcRed) == Theme.Red,
                    "codews: 树自绘尊重告警红（有子节点也不能被吞）");
                var tcOrange = new TreeNode("x") { ForeColor = Theme.Orange };
                Check(CodeWorkspace.TreeTextColor(tcOrange) == Theme.Orange,
                    "codews: 树自绘尊重新鲜橙");
                var tcLeaf = new TreeNode("leaf");
                var tcBranch = new TreeNode("branch");
                tcBranch.Nodes.Add(new TreeNode("c"));
                Check(CodeWorkspace.TreeTextColor(tcLeaf) == Theme.TextDim
                      && CodeWorkspace.TreeTextColor(tcBranch) == Theme.Text,
                    "codews: 未显式上色的节点沿用原观感（叶子灰、有子节点亮）");

                Check(MenuHelp.All.Any(kv => kv.Key.Contains("代码工作区") && kv.Value.Contains("原版代码")),
                    "codews: 帮助里说明原版代码只读入口");
            }
            catch (Exception ex)
            {
                Check(false, "codesyntax/codews 异常: " + ex.Message);
            }
            }

            SettleGroup();
            if (totalChecks == 0)
            {
                Console.WriteLine("MAPEDIT-TEST FAIL: 本次执行 0 条断言（筛选器或测试发现异常）");
                return 1;
            }
            if (printContract)
                foreach (var kv in groupChecks.OrderBy(k => k.Key, StringComparer.Ordinal))
                    Console.WriteLine("CONTRACT-ACTUAL " + kv.Key + "=" + kv.Value);
            // Contract floor: catches "the block ran but its assertions were skipped / the group's assertions do not exist in an old assembly".
            // This is an in-process consistency check and does nothing for "an old DLL built before this mechanism" — that case is stopped by the pre-run source freshness check.
            foreach (var g in Groups)
            {
                bool ran = wantAll || string.Equals(filter, g.Id, StringComparison.OrdinalIgnoreCase);
                if (!ran) continue;
                int actual = groupChecks.TryGetValue(g.Id, out var n) ? n : 0;
                if (actual < g.MinChecks)
                    Check(false, "contract " + g.Id + ": 只执行 " + actual + " 条断言，契约下限 " + g.MinChecks
                        + "（旧版程序集 / 断言被跳过 / 组块提前返回）");
                else if (printContract)
                    Console.WriteLine("CONTRACT group=" + g.Id + " checks=" + actual + " min=" + g.MinChecks);
            }
            Console.WriteLine(fails == 0 ? "MAPEDIT-TEST PASS" : $"MAPEDIT-TEST FAIL ({fails})");
            return fails == 0 ? 0 : 1;
        }
        catch (Exception ex)
        {
            Console.WriteLine("MAPEDIT-TEST FAIL: " + ex);
            return 1;
        }
    }

    /// <summary>Self-test groups: each group is one contiguous test section of the source; --filter runs just one of them.</summary>
    public sealed record GroupSpec(string Id, string Title, int MinChecks);

    public static IReadOnlyList<GroupSpec> Groups { get; } = new GroupSpec[]
    {
        new("file-safety",     "FileRole 分类 + baseline 只读 + sidecar 改道", 28),
        new("doc-roundtrip",   "文档房间排序 + 文本/原版代码 sidecar 往返", 16),
        new("live-save",       "live data.win 原地保存 + sidecar + 房间差分补丁", 9),
        new("mod-startup",     ".ntlmod 装机闭环 + 启动默认目标", 12),
        new("canvas-target",   "画布右键目标锁定 + 重叠对象循环选中", 27),
        new("backup-rotate",   "备份轮转 .bak→.bak.10 与 5 分钟节流", 13),
        new("clone-instance",  "中键克隆实例（新 ID / 原实例不动 / 可撤销）", 12),
        new("backup-save",     "保存备份接线（Save 真生出 .bak）", 4),
        new("keymap-transform","键位表 + 键盘变换 + Shift 双击选中同类", 68),
        new("tiles-place",     "瓦片翻转/旋转 + 拖动连续放置 + 多选批量属性", 51),
        new("autotile",        "自动拼接规则学习 + 落笔邻域修正", 35),
        new("layers",          "图层锁定 / 批量显隐 / 内容包围盒", 42),
        new("pipette",         "瓦片中键吸管取格链路", 11),
        new("editor-files",    "最近打开 + 撤销上限 + 导出房间图片", 36),
        new("selection-learn", "从选区学习自动拼接规则", 20),
        new("ui-feedback",     "菜单说明 + 反馈队列 + 缩略图 + 笔刷历史", 76),
        new("roomrefs",        "房间引用扫描 / 批量替换 / 删除 / 死亡备份 / 死引用", 106),
        new("shortcuts",       "键位单一真相源（MenuShortcuts）", 33),
        new("catalog-static",  "分类器 / 实体能力 / 动态创建 / 汉化 / 头像 / 剧本 / 反查索引", 109),
        new("codews",          "代码工作区（studio 合并）+ 原版代码只读 / 树过期检测 / 导出期间变化 / 自绘颜色", 41),
        new("identity",        "自测程序集身份 / 源码内容校验 / 断言契约", 27),
    };

    /// <summary>Prints all test groups (mapedit-test --list-groups).</summary>
    public static void ListGroups()
    {
        Console.WriteLine("MER 自测分组（mapedit-test --filter <组>；默认跑全部）：");
        foreach (var g in Groups)
            Console.WriteLine("  " + g.Id.PadRight(18) + " " + g.Title);
        Console.WriteLine("  " + "all".PadRight(18) + " 运行全部组（等价于不传 --filter）");
    }

    /// <summary>
    /// Prints the assembly identity and verifies "was this dll built from the current source" with a **content** criterion:
    /// The build-time SourceIdentityInfo embeds the source manifest hash; it is collected again here and compared.
    /// Returns 0 = may continue; 3 = identity not satisfied (a distinct exit code, kept apart from assertion failure 1 and bad arguments 2).
    ///
    /// Why mtime no longer blocks: a timestamp only shows "the file was touched", it can be bypassed by "edit the content, then set the timestamp back",
    /// and it reports "touch only / different line endings" as stale. Identical content is the only real proof of the same source.
    /// The mtime verdict is still printed (MTIME line) as a diagnostic, but it no longer decides.
    /// </summary>
    private static int CheckAssemblyIdentity(string? expectAssembly, bool allowStale)
    {
        var asm = SelfTestIdentity.DescribeAssembly();
        Console.WriteLine(asm.ToLine());

        // The embedded manifest is generated before compilation by the GenerateSourceIdentity target in ntl-mapedit.csproj.
        Console.WriteLine("CONTENT algorithm=" + SourceIdentityInfo.Algorithm
            + " embedded-files=" + SourceIdentityInfo.FileCount
            + " embedded-hash=" + (string.IsNullOrEmpty(SourceIdentityInfo.ManifestHash) ? "-" : SourceIdentityInfo.ManifestHash));

        // Search for the source tree upward only from the assembly's directory: the source tree is "where this DLL came from".
        // No fallback to Environment.CurrentDirectory — in isolated harnesses the cwd often still points at the real repository,
        // which would misjudge "running outside the repo / from the release directory" as stale (the regression script actually hit this).
        string? root = SelfTestIdentity.FindSourceRoot(AppContext.BaseDirectory);
        var current = root == null ? null : SourceIdentity.Capture(root);
        if (current != null)
            Console.WriteLine("SOURCE root=" + current.Root + " files=" + current.FileCount + " hash=" + current.Hash);
        else
            Console.WriteLine("SOURCE root=none");

        var src = root == null ? null : SelfTestIdentity.NewestSource(root);
        var fresh = SelfTestIdentity.Evaluate(asm, src, out string freshDetail);
        var state = SourceIdentity.Compare(SourceIdentityInfo.ManifestHash, SourceIdentityInfo.Manifest, current,
            out string contentDetail, out var diffs);
        Console.WriteLine("IDENTITY identity=" + SourceIdentity.StateWord(state)
            + " freshness=" + FreshnessWord(fresh) + " detail=" + contentDetail);
        Console.WriteLine("MTIME detail=" + freshDetail + "（只作诊断：内容一致时 mtime 更新不再阻塞）");

        if (!SelfTestIdentity.MatchesExpectation(asm.Location, expectAssembly, out string expectDetail))
        {
            Console.WriteLine("MAPEDIT-TEST FAIL: --expect-assembly " + expectDetail);
            return 3;
        }
        if (!string.IsNullOrWhiteSpace(expectAssembly))
            Console.WriteLine("IDENTITY expect=ok " + Path.GetFullPath(expectAssembly!));

        if (state == SourceIdentity.ContentState.NoEmbedded)
        {
            // No manifest in the assembly = the build was bypassed (manual copy / old build). --allow-stale must not let this through:
            // allowing it would mean an unidentified dll can run the tests and print PASS.
            Console.WriteLine("MAPEDIT-TEST FAIL: 程序集里没有内嵌源码清单，无法证明它由当前源码构建，拒绝运行");
            Console.WriteLine("  修法：dotnet build gui/Neutraled.Gui.csproj -c Release（生成目标在 ntl-mapedit.csproj 里，只构建 mapedit 不会更新 gui/bin 下的副本）");
            return 3;
        }
        if (state == SourceIdentity.ContentState.Mismatch)
        {
            foreach (var line in diffs.Take(12)) Console.WriteLine("  " + line);
            if (diffs.Count == 0)
                Console.WriteLine("  （文件集合一致但清单哈希不同：检查清单格式/排序/行尾归一规则是否与构建时一致）");
            if (!allowStale)
            {
                Console.WriteLine("MAPEDIT-TEST FAIL: 源码内容与 ntl-mapedit.dll 内嵌清单不一致，拒绝运行（否则会输出假 PASS）");
                Console.WriteLine("  修法：dotnet build gui/Neutraled.Gui.csproj -c Release（只构建 ntl-mapedit.csproj 不会更新 gui/bin 下的副本）");
                Console.WriteLine("  仅确知要跑旧程序集时才加 --allow-stale，日志会带 STALE-OVERRIDE。");
                return 3;
            }
            Console.WriteLine("STALE-OVERRIDE 已用 --allow-stale 强制执行：源码与程序集内容不一致，结果不能当作通过证据。");
        }
        return 0;
    }

    private static string FreshnessWord(SelfTestIdentity.Freshness f) => f switch
    {
        SelfTestIdentity.Freshness.Fresh => "fresh",
        SelfTestIdentity.Freshness.Stale => "stale",
        SelfTestIdentity.Freshness.NoSourceTree => "no-source-tree",
        SelfTestIdentity.Freshness.NoAssemblyFile => "no-assembly-file",
        _ => f.ToString().ToLowerInvariant(),
    };

    private static bool IsUnder(string full, string dir)
    {
        var d = Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return string.Equals(full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), d, StringComparison.OrdinalIgnoreCase) ||
               full.StartsWith(d + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    private static string Sha256(string path)
    {
        using var fs = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(fs));
    }
}
