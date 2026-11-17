using System.Drawing;
using System.IO.Compression;
using System.Security.Cryptography;
using UndertaleModLib.Models;

namespace NtlMapEdit;

/// <summary>
/// 无 UI 的 mer 编辑安全自检：FileRole 四类、baseline/live 的 data.win 与 sidecar 写盘、
/// 启动默认目标。fixture 只建在调用者给的临时目录里，不读写真实 backup。
/// 用法：ntl-gui.exe mapedit mapedit-test &lt;src data.win&gt; &lt;workDir&gt;
/// </summary>
public static class MapeditSelfTest
{
    public static int Run(string src, string workDir)
    {
        int fails = 0;
        void Check(bool ok, string label)
        {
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

            // 安全闸：fixture 绝不能落在真实游戏目录（尤其 backup）里。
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
            // File.Copy 会继承原版 backup 的 ReadOnly 属性；这里主动清掉，
            // 确保 baseline 被拒是 FileRole 守卫的结果，而不是操作系统的只读权限。
            File.SetAttributes(liveWin, FileAttributes.Normal);
            File.SetAttributes(baselineWin, FileAttributes.Normal);
            Console.WriteLine("FIXTURE " + fixture);
            Note($"src={src} ({srcInfo.Length} B)");
            Note("真实 backup 未触碰；以下写操作只发生在 fixture。");

            // ---------------- FileRole.Classify 四类 ----------------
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

            // ---------------- baseline data.win：拒绝写盘且字节/目录不变 ----------------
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
                var res2 = doc.Save(baselineWin); // 不传 gameRoot，走自动探测 + backup 结构兜底
                Check(!res2.Ok, "baseline: 默认 gameRoot 路径也拒绝（不依赖游戏根探测）");
            }
            Check(Sha256(baselineWin) == baselineHashBefore, "baseline: data.win 字节不变（SHA256）");
            Check(new FileInfo(baselineWin).Length == baselineLenBefore, "baseline: data.win 大小不变");
            Check(!File.Exists(baselineWin + ".bak"), "baseline: 未创建 data.win.bak");
            Check(!File.Exists(baselineWin + ".ntlsave.tmp"), "baseline: 未留下 .ntlsave.tmp");

            // ---------------- baseline 编辑：sidecar 改道 Neutraled/editor（data.win 不动）----------------
            // Round3 语义：打开原版基线就能直接编辑对话/战斗/剧情；编辑数据写 Neutraled/editor/，不碰 backup。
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

            // backup 内的 sidecar 仍受基线闸门保护（显式 allow 才会写）。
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

            // ---------------- 房间流程排序：每房一次、主线编号递增、支线紧随前置主线 ----------------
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
                    // 同一前置主线下的多条支线会连续排在一起：前一行可以是主线，也可以是同编号的支线。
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

            // ---------------- 文本改写 / 原版代码步骤：sidecar 往返 ----------------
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

            // ---------------- live data.win：允许原地保存并真正落盘 ----------------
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

            // ---------------- live sidecar：允许写并重读 ----------------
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

            // ---------------- 房间差分：diff -> RoomPatchApply -> 再 diff 为空（地图改动进 mod，data.win 只是中间量）----------------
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
                // 内存里重放同一份编辑（editedWin 只是磁盘副本，编辑本身没写盘），再验证回灌闭环。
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

            // ---------------- .ntlmod 装机闭环：导出包 -> Neutraled/mods/<id>/<author>/<leaf> ----------------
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

            // ---------------- 启动默认目标：最近文件 -> live chapter1，绝不 backup ----------------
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

            // ---------------- 画布右键目标锁定：菜单必须作用于光标下那个实体，而不是当时的 Selection ----------------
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
                    // 拾取：把 A 挪到空旷处，光标下命中的必须就是它。
                    a.X = 100000;
                    a.Y = 100000;
                    var hit = RoomGeometry.PickInstance(roomInst, new PointF(100000f, 100000f), true);
                    Check(ReferenceEquals(hit, a), "rightclick: PickInstance 命中光标下的实例");
                    var far = RoomGeometry.PickInstance(roomInst, new PointF(500000f, 500000f), true);
                    Check(far == null || !ReferenceEquals(far, a),
                        "rightclick: PickInstance 在远处不误命中该实例");

                    // 右键那一刻锁定 A；之后选择怎么变都不影响菜单目标。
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

                    // 目标被删：解析失败，绝不退回到别的实体（旧 bug 会去编辑 B）。
                    docTarget.PushUndo();
                    RoomEdit.RemoveInstance(roomInst, a);
                    Check(target.Resolve(docTarget) == null,
                        "rightclick: 目标删除后解析为 null（不回落到其它实体）");
                    docTarget.SelectOnly(b);
                    var gone = target.Resolve(docTarget);
                    Check(gone == null && !ReferenceEquals(gone, b),
                        "rightclick: 目标删除 + 选中别的实体时也不会误编辑 B");

                    // 撤销会整体 Clone 房间实例（引用失效、InstanceID 不变）：按 ID 找回同一个实体。
                    Check(docTarget.Undo(), "rightclick: Undo 生效（恢复被删实例）");
                    var restored = target.Resolve(docTarget);
                    Check(restored != null && restored.InstanceID == a.InstanceID && !ReferenceEquals(restored, a),
                        "rightclick: Undo 重建实例后按 InstanceID 找回同一实体（引用已换）");

                    // 换房间：旧右键目标作废，不会指向新房间里的同 ID 实体。
                    var otherRoom = gdTarget.Rooms.FirstOrDefault(r => !ReferenceEquals(r, roomInst));
                    if (otherRoom != null)
                    {
                        docTarget.OpenRoom(otherRoom);
                        Check(target.Resolve(docTarget) == null,
                            "rightclick: 切换房间后旧右键目标解析为 null");
                    }
                    else Note("SKIP rightclick: fixture 只有一个房间，跳过换房间断言");

                    // 空白处右键：房间级菜单，没有实体目标。
                    docTarget.OpenRoom(roomInst);
                    var blank = CanvasMenuTarget.Capture(docTarget, null);
                    Check(!blank.IsInstance && blank.Resolve(docTarget) == null,
                        "rightclick: 空白处右键是房间级菜单（无实体目标）");

                    // 跨房间实例：不能照抄 InstanceID 去当前房间，避免撞上同 ID 的别的实体。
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

            // ---------------- P0 重叠对象循环选中：PickAll 整摞命中顺序 + NextInCycle 循环决策 ----------------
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

                    var helperObj = new UndertaleGameObject();   // 无 sprite → RoomGeometry.IsHelper 认定为辅助标记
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

                    // NextInCycle：唯一选中在整摞里 → 下一个；末尾回到第 0 个；否则给最靠前的。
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

            // ---------------- P0 备份轮转：.bak → .bak.1 … → .bak.10，5 分钟内节流，旧编号备份清理 ----------------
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

            // ---------------- P0 中键克隆：CloneInstance 实例级复制（新 ID、原实例不动、可撤销） ----------------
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

            // ---------------- P0 保存备份接线：Save 真的生出 .bak，且 5 分钟内第二次保存不自刷 ----------------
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

            // ---------------- task-5 键位表：默认表、情境优先级（V 翻转 vs 选择工具）、显示与存取 ----------------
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

            // ---------------- task-5 键盘变换：ScaleX/ScaleY/Rotation 语义、等比、下限、翻转与多选撤销 ----------------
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

            // ---------------- task-5 Shift+双击选中同类：RoomEdit.SameObjectInstances 跨层收集同一对象 ----------------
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

            // ---------------- task-6 A 原生瓦片翻转/旋转：TileFlags 位语义 + ApplyTileFlags 写回/撤销 ----------------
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

            // ---------------- task-6 B 放置工具拖动连续放置：PlaceDragTracker 去重与栅格换算 ----------------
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

            // ---------------- task-6 C 多选批量属性：TryGetUniform / SetAll / MoveSelectionToLayer ----------------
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

            // ---------------------------------------------------------- task-7 D: 自动拼接规则（纯逻辑 + JSON）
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

            // ---------------------------------------------------------- task-7 E: 落笔后邻域修正（FixNeighbors）
            {
                using var gdAt = new GameData(liveWin);
                var roomAt = RoomEdit.CreateBlankRoom(gdAt.Data, gdAt.Rooms.First(), "room_task7_autotile");
                roomAt.Width = 640;   // 模板房间只有 17×12 格（16px tileset），放大到 40×40 才能测到 (14,14)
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

            Console.WriteLine(fails == 0 ? "MAPEDIT-TEST PASS" : $"MAPEDIT-TEST FAIL ({fails})");
            return fails == 0 ? 0 : 1;
        }
        catch (Exception ex)
        {
            Console.WriteLine("MAPEDIT-TEST FAIL: " + ex);
            return 1;
        }
    }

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
